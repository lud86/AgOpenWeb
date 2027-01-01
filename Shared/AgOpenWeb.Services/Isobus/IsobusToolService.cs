// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Profile;
using AgOpenWeb.Services.Section;

namespace AgOpenWeb.Services.Isobus;

/// <summary>
/// Makes an AgOpenWeb tool of the ISOBUS implement that is connected, once, and picks that tool again each time the
/// implement comes back (lud86 fork). AOG-TaskController says over UDP that an implement is there (PGN 240, 246) and
/// keeps the description it was sent on disk; this service reads it there, so both must run on the same computer.
/// Which implement has which tool is kept in <c>isobus-tools.json</c> in the data folder.
/// <para>A tool is picked by itself only when nothing can move or spray: no field open, no AutoSteer, no section on.
/// Otherwise it waits for that, or for the operator's press. The operator's own changes to the tool are kept; a changed
/// description is only offered.</para>
/// Threads: UDP's thread, a timer of its own and the web commands, all under one lock; settings are changed only in
/// <c>onLoop</c> (the host loop), never with the lock held.
/// </summary>
public sealed partial class IsobusToolService : IDisposable
{
    public const string FileName = "isobus-tools.json";
    private const byte TcSource = 0x80, PgnHeartbeat = 0xF0, PgnElements = 0xF6, PgnMessage = 0xDD;
    private const long Never = long.MinValue / 2, AliveMs = 1500, SettleMs = 2000, GoneMs = 5000, WidthMs = 8000;
    private const int SayingMs = 20000; // an implement that never stops changing its places is taken as it is

    /// <summary>What the operator is doing: a tool changes by itself only when idle, and on a press unless working.</summary>
    public enum Activity { Idle, FieldOpen, Working }

    private sealed record Known(string Name, string Profile, string Stamp);
    private sealed record Found(ImplementPool Pool, ImplementLayout Layout);

    private readonly object _lock = new();
    private readonly IUdpCommunicationService _udp;
    private readonly IToolProfileService _tools;
    private readonly IConfigurationService _config;
    private readonly ConfigurationStore _store;
    private readonly Func<Activity> _activity;
    private readonly Action<Action> _onLoop;
    private readonly string _tcFolder, _file;
    private readonly LiveGeometry _live;
    private double[]? _behind; // m behind the hitch, for each of the implement's sections, while it says so
    private double _moved; // m further back by the operator's own settings
    private readonly Func<long> _now;
    private readonly Dictionary<string, (DateTime Written, Found? Found)> _read = new();
    private readonly List<Known> _known;
    private readonly Dictionary<int, long> _counts = new(); // section counts heard, and when
    private readonly HashSet<ulong> _names = new();         // implements in the task controller's list of dosers
    private int _generation = -1;
    private long _heard = Never, _since = Never, _present = Never, _sections = Never;
    private int _count = -1;
    private Found? _found;
    private bool _missing, _several, _settled, _applying;
    private string _activeThen = "", _event = "";
    private int _eventId;
    private Timer? _timer;

    public IsobusToolService(IUdpCommunicationService udp, IToolProfileService tools, IConfigurationService config, ConfigurationStore store,
        Func<Activity> activity, Action<Action> onLoop, string dataFolder, string? tcFolder = null, Func<long>? now = null, LiveGeometry? live = null)
    {
        _udp = udp; _tools = tools; _config = config; _store = store; _activity = activity; _onLoop = onLoop;
        _tcFolder = tcFolder ?? TaskControllerFolder();
        _file = Path.Combine(dataFolder, FileName);
        _live = live ?? LiveGeometry.Shared;
        _now = now ?? (() => Environment.TickCount64);
        _known = ReadKnown();
        _linesFile = Path.Combine(dataFolder, "isobus-lines.json");
        _keptLines = ReadLines();
        _udp.DataReceived += OnData;
    }

    public void Start() => _timer ??= new Timer(_ => { try { Tick(); } catch (Exception ex) { Debug.WriteLine($"[IsobusTool] {ex}"); } }, null, 500, 500);

    /// <summary>The implement whose tool is in use, section n of the one being section n of the other; else null.</summary>
    public ImplementPool? InUsePool { get { lock (_lock) return InUse() && _found!.Layout.Map == null ? _found.Pool : null; } }
    public LiveGeometry Said => _live;

    public void Dispose()
    {
        _timer?.Dispose();
        _udp.DataReceived -= OnData;
        IsobusSectionMap.Set(null);
        SectionShift.Set(null);
        SectionShift.SetEdges(null);
        SectionShift.SetTimes(null);
    }

    /// <summary>AOG-TaskController's own folder on this computer (its Settings::get_base_config_dir).</summary>
    internal static string TaskControllerFolder()
    {
        var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        var root = !string.IsNullOrEmpty(xdg) ? xdg
            : OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        return Path.Combine(root, "AOG-TaskController");
    }

    private void OnData(object? sender, UdpDataReceivedEventArgs e)
    {
        if (e.PGN is not (PgnHeartbeat or PgnElements or PgnMessage)) return;
        var data = e.Data;
        if (data.Length < 6 || data[2] != TcSource || data.Length < data[4] + 5) return;
        var b = data.AsSpan(5, data[4]);
        lock (_lock)
        {
            if (e.PGN == PgnHeartbeat)
            {
                if (b.Length < 2) return;
                _heard = _now();
                _counts[b[1]] = _heard;
                return;
            }
            if (e.PGN == PgnMessage)
            {
                // Said once when an implement connects: "Implement: ZA-TS (16 sections, 36.00 m)".
                if (WidthSaid().Match(Encoding.UTF8.GetString(b)) is { Success: true } m)
                    _said = (int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), _now());
                return;
            }
            if (b.Length < 4) return;
            int generation = BinaryPrimitives.ReadUInt16LittleEndian(b);
            if (generation != _generation) { _generation = generation; _names.Clear(); }
            if (b[3] == 0) _names.Clear();
            else if (b.Length >= 12) _names.Add(BinaryPrimitives.ReadUInt64LittleEndian(b[4..]));
        }
    }

    [GeneratedRegex(@"Implement: .*\((\d{1,3}) sections, (\d{1,3}\.\d+) m\)")]
    private static partial Regex WidthSaid();
    private (int Sections, double Width, long At) _said = (0, 0, Never);

    // The width the task controller said for the implement that is there now, or null.
    private double? SaidWidth() => _said.Sections == _count && _said.At > _since - 10000 ? _said.Width : null;

    /// <summary>Twice a second.</summary>
    public void Tick()
    {
        Action? work = null;
        lock (_lock)
        {
            long now = _now();
            Recognise(ref work);
            bool alive = now - _heard < AliveMs;
            var counts = _counts.Where(c => c.Key > (HasTank ? 1 : 0) && now - c.Value < AliveMs).Select(c => c.Key).ToList();
            // Without sections an implement is still known by the dosers it lists.
            int count = !alive ? -1 : counts.Count > 0 ? counts[0] : _names.Count > 0 && !HasTank ? 0 : -1;
            // The task controller reports none for a moment while its implements reconnect.
            if (counts.Count > 0) _sections = now;
            else if (alive && _count > 0 && now - _sections < GoneMs) count = _count;
            _several = counts.Count > 1;
            if (count >= 0) _present = now;
            else if (now - _present > GoneMs) Forget();
            if (count >= 0 && (count != _count || _several))
            {
                Forget();
                _count = count; _since = now;
            }
            if (_count >= 0 && count >= 0 && !_several && _found == null && now - _since > (Expected(_count) ? 0 : SettleMs))
            {
                _found = Find(_count);
                _missing = _found == null;
                // Its description has no width: wait for the one the task controller says, a moment later.
                // Still saying its sections: a tool made now would have some of them in the wrong place.
                if (_found != null && !_live.QuietFor(Expected(_count) ? 500 : 1200) && now - _since < SayingMs) _found = null;
                else if (_found != null && Live(_found.Pool) is { } live) _found = live;
                else if (_found != null && NoWidth(_found))
                {
                    if (SaidWidth() is { } said) _found = _found with { Layout = ImplementLayout.From(_found.Pool, said) };
                    else if (now - _since < WidthMs) _found = null;
                }
                if (_found != null) { _activeThen = _store.ActiveToolProfileName; _settled = false; }
            }
            // Taken at once because it was expected: the task controller may have written a new description since.
            else if (_found != null && !_checked && now - _since > 2 * SettleMs)
            {
                _checked = true;
                if (Find(_count) is { } again && again.Pool != _found.Pool) _found = Live(again.Pool) ?? (NoWidth(again) ? _found : again);
            }
            // Another width set in the implement since: a changed description, offered like any other.
            else if (_found != null && _live.Quiet && Live(_found.Pool) is { } now2 && now2.Layout.Stamp != _found.Layout.Stamp) _found = now2;
            if (_found != null && !_settled && !_applying)
            {
                var active = _store.ActiveToolProfileName;
                if (KnownOf(_found) is not { } known) { Create(_found); known = KnownOf(_found); }
                if (known == null || known.Profile == active || active != _activeThen) _settled = true; // there, or the operator chose another
                else if (_activity() == Activity.Idle) work = Load(known.Profile);
            }
            // Only for a task controller that asks for every section of the implement: it can group those that lie
            // over each other itself (groupOverlappingSections), and then its count is the tool's.
            IsobusSectionMap.Set(InUse() && _count == _found!.Pool.SectionCount ? _found.Layout.Map : null);
            // Not while the implement is still saying its new places.
            if (_live.Quiet || !InUse()) SetWhereItWorks();
        }
        if (work != null) _onLoop(work);
    }

    // The implement with the widths and places it says while connected, once it said them all. Its distance behind the
    // tractor isn't the tool's: a spreader's is where the fertiliser lands (Shift).
    private Found? Live(ImplementPool pool)
    {
        if (_live.Of(pool) is not { } said || said.Booms.Any(b => b.Sections.Any(s => s.Y == null || s.Width is not > 0))) return null;
        var fixedX = said with { Booms = said.Booms.Zip(pool.Booms, (s, p) => s with { Sections = s.Sections.Zip(p.Sections, (a, b) => a with { X = b.X }).ToList() }).ToList(), ConnectorX = pool.ConnectorX };
        return new Found(pool, ImplementLayout.From(fixedX));
    }

    // Where each section works, ahead of the tool in use, from what the implement says now (another fertiliser moves it).
    private double[]? Shift()
    {
        _behind = null; _moved = 0; _toolBehind = 0;
        if (_found == null || _live.Of(_found.Pool) is not { } live) return null;
        double hitch = live.ConnectorX ?? 0;
        _behind = live.Booms.SelectMany(b => b.Sections).Select(s => (hitch - s.X!.Value) / 1000).ToArray();
        // Strips cut out of several rows lie in one line: which row's place would be the strip's isn't known.
        if (!InUse() || _found.Layout.Map != null || _behind.Length != _store.NumSections) return null;
        var t = _store.Tool;
        var f = _found.Layout;
        // Counted from where the tool would be by the implement's description: a distance the operator changes in the
        // tool's settings moves the tool, and the whole pattern with it, by the difference.
        bool towed = t.IsToolTrailing || t.IsToolTBT;
        double tool = towed ? f.TrailingHitch + f.ToolToPivot : t.IsToolFrontFixed ? -f.FromHitch : f.FromHitch;
        _toolBehind = tool;
        _moved = Math.Round((towed ? t.TrailingHitchLength + t.TrailingToolToPivotLength : t.IsToolFrontFixed ? -t.WorkingPointFromHitch : t.WorkingPointFromHitch) - tool, 2);
        var ahead = _behind.Select(b => Math.Round(tool - b, 3)).ToArray();
        return ahead.All(a => Math.Abs(a) < 0.05) ? null : ahead;
    }

    private void SetWhereItWorks()
    {
        var ahead = Shift();
        _lines = ahead == null || Curve() <= 0.05 ? null : FindLines();
        if (_lines is { } lines)
        {
            // The lines are for the middle of the pattern; its curve stays.
            double middle = _behind!.Max();
            SectionShift.Set(_behind!.Select(b => Math.Round(_toolBehind - lines.Off + middle - b, 3)).ToArray(),
                _behind!.Select(b => Math.Round(_toolBehind - lines.On + middle - b, 3)).ToArray());
        }
        else SectionShift.Set(ahead);
        SectionShift.SetEdges(Edges());
        SectionShift.SetTimes(UsedTimes());
    }

    private double _toolBehind; // where the tool is by the implement's description, m behind the coupling
    private LiveGeometry.Lines? _lines;
    private bool _linesTimed; // from its times: its switching points weren't said for this fertiliser
    private double Curve() => _behind is { Length: > 0 } b ? b.Max() - b.Min() : 0;

    // The implement's own times in place of the tool's look ahead. A spreader's longer one holds the distance between its two
    // lines as well, which counts already. Two zeros: nobody set them.
    private (double On, double Off)? UsedTimes()
    {
        if (!InUse() || _live.Delays(_found!.Pool) is not { } said || said.On + said.Off <= 0) return null;
        if (_lines != null) return (Math.Min(said.On, said.Off), Math.Min(said.On, said.Off));
        double on = Math.Max(0, said.On + _store.Tool.OnCorrection / 1000.0), off = Math.Max(0, said.Off + _store.Tool.OffCorrection / 1000.0);
        return (on, Math.Min(on, off)); // looking further ahead to close than to open, no section would ever open
    }

    private readonly string _linesFile;
    private readonly Dictionary<string, double[]> _keptLines;

    // It says its switching points when a fertiliser is chosen or shown, not each time it connects: the last ones it said
    // with this same pattern are kept.
    private LiveGeometry.Lines? FindLines()
    {
        _linesTimed = false;
        if (_live.Furthest(_found!.Pool) is not { } furthest) return null;
        string key = string.Create(CultureInfo.InvariantCulture, $"{Hex(_found.Pool.Name)} {furthest:0.00} {_behind!.Max():0.00}");
        var points = _live.SwitchLines(_found.Pool, _found.Layout.Width);
        if ((points ?? _live.TimedLines(_found.Pool)) is { } said)
        {
            _linesTimed = points == null;
            if (_keptLines.TryGetValue(key, out var had) && had[0] == said.On && had[1] == said.Off) return said;
            _keptLines[key] = new[] { said.On, said.Off };
            try { File.WriteAllText(_linesFile, JsonSerializer.Serialize(_keptLines)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // only for the next start
            return said;
        }
        if (!_keptLines.TryGetValue(key, out var kept)) return null;
        var lines = new LiveGeometry.Lines(kept[0], kept[1]);
        return LiveGeometry.Agree(lines, furthest, _live.Delays(_found.Pool)) ? lines : null;
    }

    private Dictionary<string, double[]> ReadLines()
    {
        try
        {
            if (File.Exists(_linesFile) && JsonSerializer.Deserialize<Dictionary<string, double[]>>(File.ReadAllText(_linesFile)) is { } read)
                return read.Where(l => l.Value is { Length: 2 }).ToDictionary(l => l.Key, l => l.Value);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }

    private bool _checked;
    private readonly HashSet<string> _recognised = new(); // implements whose tool was picked on their address claim

    // An implement met before claims its address some seconds after it is switched on, long before the task controller has
    // read its description: its tool can be picked then. Once for each implement, and not when two of them are there.
    private void Recognise(ref Action? work)
    {
        if (_found != null || _applying || _known.Count == 0) return;
        var there = _known.Where(k => ulong.TryParse(k.Name, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong n) && _live.IsThere(n) && !(HasTank && Made(k)?.Widths.Length == 1)).ToList();
        if (there.Count != 1 || _recognised.Contains(there[0].Name) || _activity() != Activity.Idle) return;
        _recognised.Add(there[0].Name);
        var tool = there[0];
        if (tool.Profile != _store.ActiveToolProfileName && File.Exists(Path.Combine(_tools.ToolsDirectory, tool.Profile + ".json"))) work = Load(tool.Profile);
    }

    // The task controller's last description with this number of sections is of an implement that is on the bus.
    private bool Expected(int count) => Find(count) is { } f && KnownOf(f) != null && _live.IsThere(f.Pool.Name);

    private static bool NoWidth(Found f) => f.Layout.Notes.Contains(ImplementLayout.NoteWidth);

    // Without a width there is nothing to compare: the tool keeps what it has.
    private static bool Changed(Known? known, Found f) => known != null && !NoWidth(f) && known.Stamp != f.Layout.Stamp && !OneSided(known, f);

    // One side works wider or narrower than the other for now: a spreader along a border, its headland control. The tool
    // stays as it is, and with it the distance between passes; only where the sections lie follows (Edges).
    private static bool OneSided(Known? known, Found f)
    {
        if (known == null || f.Layout.Map != null || Made(known) is not { } made) return false;
        var w = f.Layout.Widths;
        return made.Widths.Length == w.Count && Even(made.Widths) && !Even(w);
        static bool Even(IReadOnlyList<double> w) => Enumerable.Range(0, w.Count).All(i => Math.Abs(w[i] - w[w.Count - 1 - i]) < 0.03);
    }

    // The widths and the offset its tool was made with.
    private static (double[] Widths, double Offset)? Made(Known known)
    {
        var part = known.Stamp.Split('/');
        if (part.Length < 2 || !double.TryParse(part[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double offset)) return null;
        var widths = part[0].Split(',').Select(p => double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : double.NaN).ToArray();
        return widths.Any(double.IsNaN) ? null : (widths, offset);
    }

    private (double Left, double Right)[]? Edges()
    {
        if (!InUse() || KnownOf(_found!) is not { } known || !OneSided(known, _found!)) return null;
        // An offset the operator corrected moves these too.
        double at = Math.Round(_found!.Layout.Offset + _store.Tool.Offset - Made(known)!.Value.Offset - _found.Layout.Width / 2, 3);
        var edges = new (double, double)[_found.Layout.Widths.Count];
        for (int i = 0; i < edges.Length; i++) { double right = Math.Round(at + _found.Layout.Widths[i], 3); edges[i] = (at, right); at = right; }
        return edges;
    }

    private void Forget() { _found = null; _checked = false; _behind = null; _missing = false; _count = -1; _settled = false; }

    // The tool in use is this implement's, with the sections its description gives.
    private bool InUse() => _found != null && KnownOf(_found) is { } k && k.Profile == _store.ActiveToolProfileName
        && _store.NumSections == _found.Layout.Widths.Count;

    // Its tool, as long as that still exists.
    private Known? KnownOf(Found f)
    {
        var name = Hex(f.Pool.Name);
        return _known.FirstOrDefault(k => k.Name == name && File.Exists(Path.Combine(_tools.ToolsDirectory, k.Profile + ".json")));
    }

    /// <summary>The tool was made for an implement with sections.</summary>
    public bool IsImplementTool(string profile) { lock (_lock) return _known.Any(k => k.Profile == profile && Made(k)?.Widths.Length > 1); }

    // The tool in use has an ISOBUS tank (AssociatedToolService): the implement with one section is that tank, never the tool.
    private bool HasTank => _store.Tool.AssociatedCommand == ToolConfig.IsobusTank && _store.NumSections > 1;

    private static string Hex(ulong name) => name.ToString("X16", CultureInfo.InvariantCulture);

    // The description the task controller wrote last among those with this number of sections: it writes an implement's
    // each time the implement connects. The dosers it lists name the implement for certain.
    private Found? Find(int count)
    {
        if (!Directory.Exists(_tcFolder)) return null;
        var all = new List<(DateTime Written, Found Found)>();
        foreach (var dir in Directory.EnumerateDirectories(_tcFolder))
        {
            if (!ulong.TryParse(Path.GetFileName(dir), NumberStyles.None, CultureInfo.InvariantCulture, out _)) continue;
            var file = new DirectoryInfo(dir).EnumerateFiles("*.ddop").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
            if (file != null && Read(file) is { } f && (f.Pool.SectionCount == count || f.Layout.Widths.Count == count)) all.Add((file.LastWriteTimeUtc, f));
        }
        var listed = all.Where(a => _names.Contains(a.Found.Pool.Name)).ToList();
        if (listed.Count > 0) all = listed; else if (count == 0) return null;
        if (all.Any(a => a.Found.Pool.SectionCount == count)) all.RemoveAll(a => a.Found.Pool.SectionCount != count);
        return all.OrderByDescending(a => a.Written).Select(a => a.Found).FirstOrDefault();
    }

    private Found? Read(FileInfo file)
    {
        if (_read.TryGetValue(file.FullName, out var had) && had.Written == file.LastWriteTimeUtc) return had.Found;
        Found? found = null;
        try
        {
            if (file.Length < 1 << 20)
            {
                var pool = ImplementPool.Parse(File.ReadAllBytes(file.FullName));
                found = new Found(pool, ImplementLayout.From(pool));
            }
        }
        catch (InvalidDataException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; } // being written: next time
        _read[file.FullName] = (file.LastWriteTimeUtc, found);
        return found;
    }

    // Made in a store of its own: the tool in use is not touched.
    private void Create(Found f)
    {
        var name = string.Concat(f.Pool.Designator.Select(c => char.IsControl(c) || "/\\:*?\"<>|".Contains(c) ? '-' : c)).Trim(' ', '.');
        if (name.Length > 50) name = name[..50].TrimEnd();
        if (ProfileNames.WhyNot(name) != null) name = "ISOBUS " + Hex(f.Pool.Name);
        var existing = _tools.GetAvailableProfiles();
        var free = name;
        for (int i = 2; ProfileNames.Twin(existing, free) != null; i++) free = string.Create(CultureInfo.InvariantCulture, $"{name} {i}");
        try
        {
            var scratch = new ConfigurationStore();
            _tools.CreateDefaultProfile(free, scratch);
            f.Layout.ApplyTo(scratch);
            _tools.Save(free, scratch);
            Remember(f, free);
            Say("created");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Say("save"); _settled = true; }
    }

    private void Remember(Found f, string profile)
    {
        _known.RemoveAll(k => k.Name == Hex(f.Pool.Name));
        _known.Add(new Known(Hex(f.Pool.Name), profile, f.Layout.Stamp));
        WriteKnown();
    }

    private void Say(string what) { _event = what; _eventId++; }

    // On the host loop: the tool in use is saved, then this one read, as the vehicle and tool picker does.
    private Action Load(string profile, Found? update = null)
    {
        _applying = true;
        return () =>
        {
            string? why = null;
            try
            {
                if (_activity() == Activity.Working || (update == null && !_forced && _activity() != Activity.Idle)) return;
                _config.SaveProfiles(_store.ActiveVehicleProfileName, _store.ActiveToolProfileName);
                if (update != null)
                {
                    var scratch = new ConfigurationStore();
                    if (!_tools.Load(profile, scratch)) { why = "save"; return; }
                    update.Layout.ApplyTo(scratch);
                    _tools.Save(profile, scratch);
                    lock (_lock) Remember(update, profile);
                }
                if (_config.LoadProfiles(_store.ActiveVehicleProfileName, profile))
                {
                    // As the picker: a combine takes only a front implement.
                    if (_store.Vehicle.Type == Models.VehicleType.Harvester && !_store.Tool.IsToolFrontFixed) _store.Tool.SetToolType("front");
                    // Its name is the one in use from now on, at the next start too.
                    _config.SaveProfilesAs(_store.ActiveVehicleProfileName, profile);
                    why = update != null ? "updated" : _event == "created" ? "made" : "picked"; // both in one go: one message
                }
                else why = "save";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { why = "save"; }
            finally
            {
                lock (_lock)
                {
                    _applying = false; _forced = false;
                    if (why != null) { _settled = true; Say(why); }
                }
            }
        };
    }
    private bool _forced;

    /// <summary>The operator's presses: <c>isotool.use</c> picks the implement's tool, <c>isotool.update</c> takes its new description.</summary>
    public void Command(string cmd)
    {
        Action? work = null;
        lock (_lock)
        {
            if (_found == null || _applying) return;
            if (_activity() == Activity.Working) { Say("working"); return; }
            if (KnownOf(_found) == null) Create(_found); // its tool was deleted
            if (KnownOf(_found) is not { } known) return;
            if (cmd == "isotool.use") { _forced = true; work = Load(known.Profile); }
            else if (cmd == "isotool.update") work = Load(known.Profile, _found);
        }
        if (work != null) _onLoop(work);
    }

    /// <summary>The operator renamed a tool: it stays its implement's.</summary>
    public void Renamed(string from, string to)
    {
        lock (_lock)
        {
            int i = _known.FindIndex(k => k.Profile == from);
            if (i < 0) return;
            _known[i] = _known[i] with { Profile = to };
            if (_activeThen == from) _activeThen = to;
            WriteKnown();
        }
    }

    /// <summary>For the screens: what is connected and its tool.</summary>
    public string StateJson()
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        lock (_lock)
        {
            bool alive = _now() - _heard < AliveMs;
            w.WriteStartObject();
            w.WriteBoolean("alive", alive);
            w.WriteString("link", !alive ? "off" : _several ? "several" : _found != null ? "found" : _missing ? "missing" : _count >= 0 ? "reading" : "none");
            w.WriteNumber("event", _eventId);
            w.WriteString("said", _event);
            if (_found is { } f)
            {
                var known = KnownOf(f);
                w.WriteString("name", f.Pool.Designator); w.WriteString("ws", Hex(f.Pool.Name));
                w.WriteString("profile", known?.Profile ?? "");
                w.WriteBoolean("active", known != null && known.Profile == _store.ActiveToolProfileName);
                w.WriteBoolean("waiting", !_settled);
                w.WriteBoolean("changed", Changed(known, f));
                w.WriteBoolean("sameSections", _store.NumSections == f.Layout.Widths.Count);
                w.WriteNumber("width", Math.Round(f.Layout.Width, 2));
                w.WriteNumber("sections", f.Layout.Widths.Count);
                w.WriteString("mount", f.Layout.Mount);
                // A curved pattern, and where the sections are drawn on the map (ahead of the tool).
                if (_behind is { } behind && behind.Any(b => Math.Abs(b) > 0.05))
                {
                    w.WriteStartObject("pattern"); w.WriteNumber("near", Math.Round(behind.Min(), 1)); w.WriteNumber("far", Math.Round(behind.Max(), 1)); w.WriteNumber("moved", _moved); w.WriteEndObject();
                }
                if (SectionShift.Ahead is { } ahead) { w.WriteStartArray("ahead"); foreach (var a in ahead) w.WriteNumberValue(a); w.WriteEndArray(); }
                if (_lines is { } lines) { w.WriteStartObject("lines"); w.WriteNumber("on", Math.Round(lines.On, 2)); w.WriteNumber("off", Math.Round(lines.Off, 2)); w.WriteEndObject(); w.WriteBoolean("linesTimed", _linesTimed); }
                if (SectionShift.Edges is { Length: > 0 } sides)
                {
                    w.WriteStartObject("sides"); w.WriteNumber("left", Math.Round(-sides[0].Left, 1)); w.WriteNumber("right", Math.Round(sides[^1].Right, 1)); w.WriteEndObject();
                }
                if (_live.Delays(f.Pool) is { } delay)
                {
                    w.WriteStartObject("delays"); w.WriteNumber("on", delay.On); w.WriteNumber("off", delay.Off);
                    w.WriteNumber("setOn", _store.Tool.LookAheadOnSetting); w.WriteNumber("setOff", _store.Tool.LookAheadOffSetting);
                    if (SectionShift.Times is { } used) { w.WriteNumber("useOn", Math.Round(used.On, 3)); w.WriteNumber("useOff", Math.Round(used.Off, 3)); }
                    w.WriteEndObject();
                }
                w.WriteStartArray("notes"); foreach (var n in f.Layout.Notes) if (n != ImplementLayout.NoteLength || _behind == null) w.WriteStringValue(n); w.WriteEndArray();
                w.WriteStartArray("booms");
                foreach (var b in f.Pool.Booms.Where(b => b.Sections.Count > 0))
                {
                    w.WriteStartObject(); w.WriteString("name", b.Name); w.WriteNumber("sections", b.Sections.Count); w.WriteEndObject();
                }
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private List<Known> ReadKnown()
    {
        try { if (File.Exists(_file)) return JsonSerializer.Deserialize<List<Known>>(File.ReadAllText(_file)) ?? new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }

    private void WriteKnown()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file + ".tmp", JsonSerializer.Serialize(_known));
            File.Move(_file + ".tmp", _file, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Say("save"); }
    }
}
