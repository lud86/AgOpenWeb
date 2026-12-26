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
using System.Threading;
using System.Threading.Tasks;
using AgOpenWeb.Models;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.Services.RateMap;

/// <summary>What is applied where the map has no value: off its zones, or in a zone without one.</summary>
public enum NoValueDose { Last, Manual, Zero }

/// <summary>A unit the doses are read and typed in: the setpoint DDI it belongs to, and the DDI's steps in one unit.</summary>
public sealed record RateUnit(string Id, int Ddi, double Steps)
{
    // ISO 11783-11: DDI 1 in 0.01 mm³/m² (1 L/ha = 100 mm³/m²), DDI 6 in 1 mg/m² (1 kg/ha = 100 mg/m²), DDI 11 in 0.001/m².
    public static readonly RateUnit[] All =
    {
        new("L/ha", 1, 10_000), new("m³/ha", 1, 10_000_000),
        new("kg/ha", 6, 100), new("t/ha", 6, 100_000),
        new("grains/m²", 11, 1_000), new("grains/ha", 11, 0.1), new("x1000 grains/ha", 11, 100),
    };
    public static RateUnit? Find(string id) => All.FirstOrDefault(u => u.Id == id);
}

/// <summary>
/// Variable rate from a prescription map (lud86 fork): finds the dose under the implement and sends it to
/// AOG-TaskController, which puts it on the ISOBUS. The TC reads no map itself; its docs/PROTOCOL.md calls the
/// sender of these messages "RateController" (source 0x70), and one sender at a time may use them.
/// <para>
/// What goes out (to the TC's own address, from the module socket, so its answers come back there): PGN 244, the
/// five rate channels, every 2 s, so the TC lists the implements' rate elements (PGN 246) and the page knows one is
/// there; while the operator has it on, PGN 242 with the setpoint on channel 1, on change and every second; PGN 247
/// when the element chosen is not on channel 1. Nothing touches an implement before the operator turns it on, and
/// it never turns itself on: not at start, not with a field.
/// </para>
/// <para>
/// Off: DDI 158 = 0 for 5 s, which hands the implement back its own rate. No position for 3 s: nothing is sent,
/// and the TC puts the implement on its default rate, with its alarm. The field closed, or the implement gone for
/// 15 s: off.
/// </para>
/// Threads: everything under <see cref="_lock"/>. The GPS cycle's worker gives the position, the UDP thread the
/// TC's answers, the host loop the commands, a 100 ms timer sends.
/// </summary>
public sealed class RateMapService : IDisposable
{
    public const byte Source = 0x70;
    private const byte TcSource = 0x80, PgnProcessData = 242, PgnChannelInfo = 244, PgnActuals = 245, PgnImplements = 246, PgnAssign = 247;
    private const int RxStateDdi = 158, HandBack = 0, AskAgain = 1, OffMap = 2;
    private const int InfoMs = 2000, ResendMs = 1000, FixMs = 3000, ReleaseMs = 5000, GoneMs = 15000, ListMs = 6000, AssignMs = 2000;
    private const string MapFile = "ratemap.json", SettingsFile = "ratemap-settings.json";

    private sealed record Element(ulong Name, int Number, int Ddi, int Mode, int Channel, int Resolved, int State, int Flags, int No, string Label, string Implement)
    {
        public string Key => string.Create(CultureInfo.InvariantCulture, $"{Name:X16}:{Number}:{Ddi}");
    }

    private readonly object _lock = new();
    private readonly IUdpCommunicationService _udp;
    private readonly IFieldService _fields;
    private readonly Func<long> _now;
    private readonly Func<bool> _otherSender;
    private Timer? _timer;

    // The field and its map.
    private string? _fieldDir;
    private (double Lat, double Lon) _origin;
    private PlacedRateMap? _map;
    private int _version, _load, _column;
    private RateUnit _unit = RateUnit.All[0];
    private double _percent = 100, _manual;
    private NoValueDose _noValue = NoValueDose.Last;

    // The implement, from the TC.
    private readonly Dictionary<int, Element> _rows = new();
    private List<Element> _elements = new();
    private int _generation = -1;
    private long _listAt = long.MinValue / 2, _seenAt = long.MinValue / 2;
    private string _chosen = "";
    private double? _actual;
    private long _actualAt = long.MinValue / 2;

    // Sending.
    private bool _on, _ask, _other;
    private long _releaseUntil = long.MinValue / 2, _infoAt = long.MinValue / 2, _sentAt = long.MinValue / 2, _assignAt = long.MinValue / 2, _otherAt = long.MinValue / 2;
    private int _infoDdi = -1, _releaseDdi;
    private long _sentValue = -1;
    private double _e, _n;
    private long _fixAt = long.MinValue / 2;
    private double? _lastMapValue;
    private string _where = "";
    private double? _target;
    private string _notice = "";

    /// <param name="now">Milliseconds, for tests.</param>
    /// <param name="otherSender">Whether RateController runs on this computer, for tests.</param>
    public RateMapService(IUdpCommunicationService udp, IFieldService fields, Func<long>? now = null, Func<bool>? otherSender = null)
    {
        _udp = udp; _fields = fields;
        _now = now ?? (() => Environment.TickCount64);
        _otherSender = otherSender ?? RateControllerRuns;
        _udp.DataReceived += OnData;
        _fields.ActiveFieldChanged += OnField;
        OnField(this, _fields.ActiveField);
    }

    public void Start() => _timer ??= new Timer(_ => { try { Tick(); } catch (Exception ex) { Debug.WriteLine($"[RateMap] {ex}"); } }, null, 100, 100);

    public void Dispose()
    {
        _timer?.Dispose();
        _udp.DataReceived -= OnData;
        _fields.ActiveFieldChanged -= OnField;
        lock (_lock)
        {
            if (_on) Send(Setpoint(RxStateDdi, HandBack)); // the implement's own rate, not the TC's 3 s alarm
            _on = false;
        }
    }

    // Windows: RateController beside us would be a second sender, and the TC would jump between the two.
    private static bool RateControllerRuns()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            var found = Process.GetProcessesByName("RateController");
            foreach (var p in found) p.Dispose();
            return found.Length > 0;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    // ---- The field ----

    private void OnField(object? sender, Field? field)
    {
        int load;
        lock (_lock)
        {
            var dir = field is { DirectoryPath.Length: > 0 } ? field.DirectoryPath : null;
            if (dir == _fieldDir && field != null && _origin == (field.Origin.Latitude, field.Origin.Longitude)) return;
            TurnOff(_on ? "field" : "");
            _fieldDir = dir;
            _origin = field != null ? (field.Origin.Latitude, field.Origin.Longitude) : default;
            SetMap(null);
            load = ++_load;
            if (dir == null) return;
        }
        // Off the host loop: a big map takes a moment to read.
        var folder = field!.DirectoryPath;
        var origin = (field.Origin.Latitude, field.Origin.Longitude);
        Loading = Task.Run(() =>
        {
            try
            {
                var path = Path.Combine(folder, MapFile);
                if (!File.Exists(path)) return;
                PlacedRateMap placed;
                using (var f = File.OpenRead(path)) placed = RateMapData.Read(f).Place(origin.Latitude, origin.Longitude);
                lock (_lock)
                {
                    if (load != _load) return; // another field since
                    SetMap(placed);
                    ReadSettings(folder);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException
                or InvalidOperationException or InvalidDataException or RateMapException)
            {
                lock (_lock) if (load == _load) _notice = "unreadable";
            }
        });
    }

    /// <summary>The field's map being read (tests wait on it).</summary>
    internal Task Loading { get; private set; } = Task.CompletedTask;

    private void SetMap(PlacedRateMap? map)
    {
        _map = map; _version++;
        _column = map?.Data.GuessColumn() ?? 0;
        _percent = 100; _manual = 0; _noValue = NoValueDose.Last;
        _lastMapValue = null; _target = null; _where = "";
        if (Selected() is { } e && _unit.Ddi != e.Ddi) _unit = RateUnit.All.First(u => u.Ddi == e.Ddi);
    }

    private void ReadSettings(string folder)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, SettingsFile)));
            var o = doc.RootElement;
            int column = _map!.Data.Columns.ToList().IndexOf(o.GetProperty("column").GetString() ?? "");
            if (column >= 0) _column = column;
            if (RateUnit.Find(o.GetProperty("unit").GetString() ?? "") is { } u) _unit = u;
            double percent = o.GetProperty("percent").GetDouble(), manual = o.GetProperty("manual").GetDouble();
            if (percent is >= 0 and <= 200) _percent = percent;
            if (manual >= 0 && double.IsFinite(manual)) _manual = manual;
            if (Enum.TryParse<NoValueDose>(o.GetProperty("noValue").GetString(), out var nv) && Enum.IsDefined(nv)) _noValue = nv;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { }
    }

    private void SaveSettings()
    {
        if (_fieldDir == null || _map == null) return;
        WriteFile(Path.Combine(_fieldDir, SettingsFile), s =>
        {
            using var w = new Utf8JsonWriter(s);
            w.WriteStartObject();
            w.WriteString("column", _map.Data.Columns[_column]);
            w.WriteString("unit", _unit.Id);
            w.WriteNumber("percent", _percent);
            w.WriteNumber("manual", _manual);
            w.WriteString("noValue", _noValue.ToString());
            w.WriteEndObject();
        });
    }

    private static void WriteFile(string path, Action<Stream> write)
    {
        var scratch = path + ".tmp";
        using (var f = File.Create(scratch)) { write(f); f.Flush(true); }
        File.Move(scratch, path, true);
    }

    // ---- The page ----

    /// <summary>Take a map in for the open field. Returns "" or the refusal's code.</summary>
    public string Import(IReadOnlyList<(string Name, byte[] Bytes)> files)
    {
        string? dir; (double Lat, double Lon) origin; int load;
        lock (_lock)
        {
            if (_on) return "on";
            if (_fieldDir == null) return "nofield";
            dir = _fieldDir; origin = _origin; load = _load;
        }
        try
        {
            var placed = RateMapReader.Read(files).Place(origin.Lat, origin.Lon);
            if (placed.DistanceFromOrigin() > 5000) return "far";
            lock (_lock)
            {
                if (_on) return "on";
                if (load != _load) return "nofield"; // closed meanwhile
                WriteFile(Path.Combine(dir, MapFile), placed.Data.Write);
                _load++;
                SetMap(placed);
                _notice = "";
                SaveSettings();
            }
            return "";
        }
        catch (RateMapException ex) { return ex.Code; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "save"; }
    }

    /// <summary>A command from the screen in control. Unknown ones and bad values are ignored.</summary>
    public void Command(string cmd, string arg)
    {
        lock (_lock)
        {
            bool number = double.TryParse(arg.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v);
            switch (cmd)
            {
                case "ratemap.on": TurnOn(); return;
                case "ratemap.off": TurnOff(""); return;
                case "ratemap.ask": if (_on) _ask = true; return;
                case "ratemap.percent" when number && v is >= 0 and <= 200: _percent = v; break;
                case "ratemap.manual" when number && v >= 0 && Fits(v): _manual = v; break;
                case "ratemap.noValue" when Enum.TryParse<NoValueDose>(arg, out var nv) && Enum.IsDefined(nv): _noValue = nv; break;
                // What the numbers mean changes only while nothing is sent.
                case "ratemap.column" when !_on && number && _map != null && v >= 0 && v < _map.Data.Columns.Count:
                    _column = (int)v; _version++; _lastMapValue = null; break;
                case "ratemap.unit" when !_on && RateUnit.Find(arg) is { } u && (Selected() is not { } s || s.Ddi == u.Ddi): _unit = u; break;
                case "ratemap.element" when !_on && _elements.Find(e => e.Key == arg) is { } chosen:
                    _chosen = chosen.Key;
                    if (_unit.Ddi != chosen.Ddi) _unit = RateUnit.All.First(x => x.Ddi == chosen.Ddi);
                    break;
                case "ratemap.remove" when !_on && _fieldDir != null:
                    try { File.Delete(Path.Combine(_fieldDir, MapFile)); File.Delete(Path.Combine(_fieldDir, SettingsFile)); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _notice = "save"; return; }
                    _load++; SetMap(null); return;
                default: return;
            }
            try { SaveSettings(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _notice = "save"; }
        }
    }

    private bool Fits(double dose) => dose * _unit.Steps <= int.MaxValue;

    private Element? Selected() => _elements.Find(e => e.Key == _chosen) ?? (_elements.Count > 0 ? _elements[0] : null);

    private void TurnOn()
    {
        if (_on) return;
        if (_other) { _notice = "other"; return; }
        if (_map == null || Selected() is not { } e) { _notice = _map == null ? "nomap" : "notool"; return; }
        if (e.Ddi != _unit.Ddi) { _notice = "unit"; return; }
        if (_map.Data.Range(_column) is not { } range || !Fits(range.Max * 2)) { _notice = "values"; return; }
        _chosen = e.Key; _seenAt = _now(); // seen now: the count to "gone" starts here
        _on = true; _notice = ""; _ask = false;
        _sentValue = -1;
        _sentAt = _infoAt = _assignAt = long.MinValue / 2;
    }

    private void TurnOff(string notice)
    {
        if (!_on) return;
        _on = false; _notice = notice;
        _releaseUntil = _now() + ReleaseMs; _releaseDdi = _unit.Ddi;
        _sentAt = long.MinValue / 2;
        _target = null; _where = "";
    }

    // ---- Position and dose ----

    /// <summary>The implement's position on the field plane, each GPS cycle.</summary>
    public void SetPosition(bool valid, double easting, double northing)
    {
        if (!valid || !double.IsFinite(easting) || !double.IsFinite(northing)) return;
        lock (_lock) { _e = easting; _n = northing; _fixAt = _now(); }
    }

    // The dose here, in the operator's unit; null with where = "default": the implement's own default rate
    // (the last dose asked for, and the map not entered yet).
    private void FindDose()
    {
        int zone = _map!.ZoneAt(_e, _n);
        if (zone >= 0 && _map.Data.Zones[zone].Values[_column] is { } v)
        {
            _lastMapValue = v;
            (_where, _target) = ("map", v * _percent / 100);
            return;
        }
        (_where, _target) = _noValue switch
        {
            NoValueDose.Zero => ("zero", 0.0),
            NoValueDose.Manual => ("manual", _manual), // as typed: the percentage is the map's
            _ => _lastMapValue is { } last ? ("last", last * _percent / 100) : ("default", (double?)null),
        };
    }

    // ---- To the task controller ----

    /// <summary>One step of the sender; the timer calls it every 100 ms.</summary>
    public void Tick()
    {
        lock (_lock)
        {
            long now = _now();
            if (now - _otherAt >= 5000)
            {
                _otherAt = now;
                _other = _otherSender();
                if (_other && _on) TurnOff("other");
            }
            if (now - _listAt > ListMs && _elements.Count > 0) { _elements = new(); _rows.Clear(); _generation = -1; }
            if (_on && Selected()?.Key != _chosen && now - _seenAt > GoneMs) TurnOff("gone");
            if (_map != null && now - _fixAt < FixMs) FindDose(); else { _target = null; _where = _map != null ? "gps" : ""; }
            if (_other || !_udp.IsTaskControllerHeard) return;

            bool releasing = !_on && now < _releaseUntil;
            int ddi = _on ? _unit.Ddi : releasing ? _releaseDdi : 0;
            if (ddi != _infoDdi || now - _infoAt >= InfoMs)
            {
                _infoDdi = ddi; _infoAt = now;
                for (byte channel = 1; channel <= 5; channel++) Send(ChannelInfo(channel, channel == 1 ? ddi : 0));
            }
            if (releasing)
            {
                if (now - _sentAt >= ResendMs) { _sentAt = now; Send(Setpoint(RxStateDdi, HandBack)); }
                return;
            }
            if (!_on) return;

            var chosen = _elements.Find(e => e.Key == _chosen);
            if (chosen == null) return;
            var strays = _elements.Where(e => e.Key != _chosen && e.Resolved == 1).ToList();
            if (now - _assignAt >= AssignMs)
            {
                _assignAt = now;
                bool alone = _elements.Count(e => e.Ddi == chosen.Ddi) == 1;
                if (chosen.Resolved != 1 && (!alone || chosen.Mode != 0)) Send(Assign(chosen, 1, 1));
                foreach (var s in strays) Send(Assign(s, 2, 0));
            }
            // Another element would get this dose too: not until the TC has taken it off the channel.
            if (strays.Count > 0) return;
            if (now - _fixAt >= FixMs) return; // no position: the TC goes to the default rate by itself after 3 s
            if (_ask) { _ask = false; Send(Setpoint(RxStateDdi, AskAgain)); }

            long value = _target is { } t ? (long)Math.Round(Math.Clamp(t * _unit.Steps, 0, int.MaxValue)) : -2;
            if (value == _sentValue && now - _sentAt < ResendMs) return;
            _sentValue = value; _sentAt = now;
            Send(value >= 0 ? Setpoint(_unit.Ddi, (int)value) : Setpoint(RxStateDdi, OffMap));
        }
    }

    private void Send(byte[] packet) => _udp.SendToTaskController(packet);

    private static byte[] Packet(byte pgn, params byte[] body)
    {
        var p = new byte[body.Length + 6];
        p[0] = 0x80; p[1] = 0x81; p[2] = Source; p[3] = pgn; p[4] = (byte)body.Length;
        body.CopyTo(p, 5);
        int crc = 0;
        for (int i = 2; i < p.Length - 1; i++) crc += p[i];
        p[^1] = (byte)crc;
        return p;
    }

    private static byte[] ChannelInfo(byte channel, int ddi)
        => Packet(PgnChannelInfo, new[] { channel, (byte)ddi, (byte)(ddi >> 8) }.Concat(ddi != 0 ? "AgOpenWeb"u8.ToArray() : Array.Empty<byte>()).ToArray());

    private static byte[] Setpoint(int ddi, int value)
        => Packet(PgnProcessData, (byte)ddi, (byte)(ddi >> 8), (byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24), 1);

    // mode 1: channel; mode 2: none, the implement's own rate.
    private static byte[] Assign(Element e, byte mode, byte channel)
    {
        var b = new byte[14];
        BinaryPrimitives.WriteUInt64LittleEndian(b, e.Name);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(8), (ushort)e.Number);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(10), (ushort)e.Ddi);
        b[12] = mode; b[13] = channel;
        return Packet(PgnAssign, b);
    }

    // ---- From the task controller ----

    private void OnData(object? sender, UdpDataReceivedEventArgs e)
    {
        if (e.PGN is not (PgnActuals or PgnImplements)) return;
        var d = e.Data;
        if (d.Length < 6 || d[2] != TcSource || d.Length < d[4] + 6) return;
        var b = d.AsSpan(5, d[4]);
        lock (_lock)
        {
            if (e.PGN == PgnImplements) ReadImplement(b);
            // Channel 1's actual rate, valid, in the DDI that goes with the setpoint's (the next number).
            else if (b.Length >= 15 && b[0] == 1 && (b[14] & 1) != 0 && BinaryPrimitives.ReadUInt16LittleEndian(b[1..]) == _unit.Ddi + 1)
            {
                _actual = BinaryPrimitives.ReadInt32LittleEndian(b[3..]) / _unit.Steps;
                _actualAt = _now();
            }
        }
    }

    private void ReadImplement(ReadOnlySpan<byte> b)
    {
        if (b.Length < 4) return;
        int generation = BinaryPrimitives.ReadUInt16LittleEndian(b), row = b[2], rows = b[3];
        if (generation != _generation) { _generation = generation; _rows.Clear(); }
        if (rows == 0) { _listAt = _now(); _elements = new(); return; }
        if (b.Length < 24 || b.Length < 24 + b[23]) return;
        _rows[row] = new Element(BinaryPrimitives.ReadUInt64LittleEndian(b[4..]), BinaryPrimitives.ReadUInt16LittleEndian(b[12..]),
            BinaryPrimitives.ReadUInt16LittleEndian(b[14..]), b[16], b[17], b[18], b[19], b[20], b[21],
            Encoding.UTF8.GetString(b.Slice(24, b[23])).Trim(), Encoding.UTF8.GetString(b[(24 + b[23])..]).Trim('\0', ' '));
        if (_rows.Count < rows) return;
        _listAt = _now();
        var before = Selected()?.Key;
        _elements = _rows.OrderBy(r => r.Key).Select(r => r.Value).Where(x => x.Ddi is 1 or 6 or 11).ToList();
        if (_elements.Exists(x => x.Key == _chosen)) _seenAt = _listAt;
        if (!_on && Selected() is { } now && now.Key != before && now.Ddi != _unit.Ddi) _unit = RateUnit.All.First(u => u.Ddi == now.Ddi);
    }

    // ---- For the screens ----

    /// <summary>The map's zones for drawing, in field metres; "[]" without one.</summary>
    public string ZonesJson()
    {
        PlacedRateMap? map; int column;
        lock (_lock) { map = _map; column = _column; }
        return map?.ZonesJson(column) ?? "[]";
    }

    public string StateJson()
    {
        lock (_lock)
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                // The button: an implement that takes a rate, or one that may (RateController has the TC).
                w.WriteBoolean("tool", _elements.Count > 0 || _on || (_other && _udp.IsTaskControllerHeard));
                w.WriteBoolean("other", _other);
                w.WriteBoolean("field", _fieldDir != null);
                w.WriteBoolean("on", _on);
                w.WriteString("notice", _notice);
                w.WriteNumber("version", _version);
                var selected = Selected();
                w.WriteStartArray("elements");
                foreach (var e in _elements)
                {
                    w.WriteStartObject();
                    w.WriteString("key", e.Key);
                    w.WriteString("name", e.Label);
                    w.WriteString("tool", e.Implement);
                    w.WriteNumber("state", e.State);
                    w.WriteBoolean("ours", e.Resolved == 1);
                    w.WriteBoolean("chosen", e == selected);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteStartArray("units");
                foreach (var u in RateUnit.All) if (selected == null || u.Ddi == selected.Ddi) w.WriteStringValue(u.Id);
                w.WriteEndArray();
                w.WriteString("unit", _unit.Id);
                w.WriteNumber("percent", _percent);
                w.WriteNumber("manual", _manual);
                w.WriteString("noValue", _noValue.ToString());
                if (_map is { } map)
                {
                    w.WriteStartObject("map");
                    w.WriteString("name", map.Data.Name);
                    w.WriteNumber("zones", map.Data.Zones.Count);
                    w.WriteNumber("column", _column);
                    w.WriteStartArray("columns");
                    foreach (var c in map.Data.Columns) w.WriteStringValue(c);
                    w.WriteEndArray();
                    if (map.Data.Range(_column) is { } r) { w.WriteNumber("min", r.Min); w.WriteNumber("max", r.Max); }
                    w.WriteEndObject();
                    w.WriteString("where", _where);
                    if (_target is { } t) w.WriteNumber("dose", Math.Round(t, 3));
                }
                if (_on && _actual is { } a && _now() - _actualAt < 3000) w.WriteNumber("actual", Math.Round(a, 3));
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }
    }
}
