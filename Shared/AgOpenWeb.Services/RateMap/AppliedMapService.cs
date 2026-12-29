// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.Isobus;

namespace AgOpenWeb.Services.RateMap;

/// <summary>
/// The map of what was applied (lud86 fork). While an ISOBUS implement in use says its rate, every stretch of ground it
/// works is recorded with that rate, whether a prescription map gives it or not: there is nothing to turn on. The screens
/// colour the worked area by it. An implement that applies several products on the same ground has them recorded one by
/// one, and the operator chooses which one is seen. Written to the job's "applied" folder every few seconds, and as a
/// shapefile when the field closes.
/// Threads: everything under <see cref="_lock"/>. The GPS cycle's worker gives the places, a timer saves, the host loop
/// brings the commands, the web server reads.
/// </summary>
public sealed class AppliedMapService : IDisposable
{
    /// <summary>Where the implement is now: each section, open or not, with the place its product lands on.</summary>
    public readonly record struct Place(bool IsOpen, Vec2 Left, Vec2 Right);

    private const string ChoiceName = "isobus-applied.json", Between = " - ";
    private readonly object _lock = new();
    private readonly Func<(string? Folder, string? Field, Wgs84 Origin)> _where;
    private readonly Func<(ImplementPool? Pool, byte? Address, string Tool)> _implement;
    private readonly Func<IReadOnlyList<(int Element, int Ddi, double Steps)>> _asked;
    private readonly LiveRates _rates;
    private readonly Func<long> _now;
    private readonly string _choices;
    private readonly Dictionary<string, AppliedRecorder> _recorders = new();
    private readonly List<string> _applied = new();
    private readonly List<AppliedStrip> _seen = new(); // the strips of the product shown
    private List<AppliedProduct> _products = new();
    private string _productsOf = "";
    private AppliedMap? _map;
    private string? _folder, _tool, _shown;
    private bool _hasJob;
    private Wgs84 _origin;
    private int _version;
    private bool _isExportDue;
    private string _said = "";
    private AppliedMap.Scale _scale;
    private int _scaleDdi, _scaledAt;
    private long _savedAt, _breakAt;
    private Timer? _timer;

    /// <param name="where">The open job's folder, the field's own without a job, null without a field; the field's; its origin.</param>
    /// <param name="implement">The ISOBUS implement in use, its address and its tool's name.</param>
    public AppliedMapService(Func<(string? Folder, string? Field, Wgs84 Origin)> where, Func<(ImplementPool? Pool, byte? Address, string Tool)> implement,
        Func<IReadOnlyList<(int Element, int Ddi, double Steps)>> asked, string dataFolder, LiveRates? rates = null, Func<long>? now = null)
    {
        _where = where; _implement = implement; _asked = asked;
        _rates = rates ?? LiveRates.Shared;
        _now = now ?? (() => Environment.TickCount64);
        _choices = Path.Combine(dataFolder, ChoiceName);
    }

    public void Start() => _timer ??= new Timer(_ => { try { Tick(); } catch (Exception ex) { Debug.WriteLine($"[Applied] {ex}"); } }, null, 1000, 1000);

    public void Dispose() { _timer?.Dispose(); lock (_lock) { if (_map != null && !_hasJob) CloseWithoutJob(); else Close(); } }

    /// <summary>Once a second: another field or job, and what was recorded to the disk.</summary>
    public void Tick()
    {
        lock (_lock)
        {
            Look();
            if (_map == null) return;
            long now = _now();
            if (now - _breakAt > 2000) BreakAll(); // no position for a while
            if (now - _savedAt >= 5000) { _savedAt = now; Save(); }
            Rescale();
        }
    }

    /// <summary>The field or the job changed: at once, for a job that is open only for the moment it takes to save.</summary>
    public void Changed() { lock (_lock) Look(); }

    private void Look()
    {
        var (folder, field, origin) = _where();
        if (folder != _folder)
        {
            bool hasJob = folder != null && folder != field;
            if (_map != null && !Follow(folder, field, hasJob)) { if (_hasJob) Close(); else CloseWithoutJob(); }
            _folder = folder; _hasJob = hasJob;
            if (folder != null && _map == null) Open(null);
        }
        _origin = origin;
    }

    // The work goes on under another folder: the job got its name, or the ground worked without a job was saved to one.
    private bool Follow(string? folder, string? field, bool hasJob)
    {
        if (folder == null || _folder == null || !hasJob || _map!.Strips.Count == 0) return false;
        var to = AppliedMap.PathFor(folder, _tool!);
        if (_hasJob)
        {
            if (Directory.Exists(_folder) || !Directory.Exists(folder)) return false;
            _map.MovedTo(to);
            return true;
        }
        if (field != _folder || File.Exists(to)) return false;
        BreakAll();
        try
        {
            _map.Save();
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Move(_map.FilePath, to);
            RemoveExports();
            _map.MovedTo(to);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    // Without a job the worked area is not kept, and the next visit begins with a clean field: what was applied stays under
    // its date.
    private void CloseWithoutJob()
    {
        if (_map!.Strips.Count > 0 || _recorders.Count > 0) PutAway();
        Close();
    }

    /// <summary>Each GPS cycle. places: the sections of the tool in use; empty without a position.</summary>
    /// <param name="speed">km/h</param>
    public void Step(IReadOnlyList<Place> places, double speed)
    {
        lock (_lock)
        {
            Look();
            if (_folder == null) return;
            var (pool, address, tool) = _implement();
            bool isSaid = pool != null && address != null && FindProducts(pool, address.Value);
            if (pool == null && _products.Count > 0) { BreakAll(); _products = new(); _productsOf = ""; }
            if (!isSaid || places.Count == 0) { BreakAll(); return; }
            if (tool != _tool || _map == null) Open(tool);
            _breakAt = _now();
            var asked = _asked();
            foreach (var p in _products) Record(pool!, address!.Value, p, places, speed, asked);
        }
    }

    // False: it says no rate now.
    private bool FindProducts(ImplementPool pool, byte address)
    {
        if (_rates.Dosers(address) is not { } said) return false;
        string key = pool.Name + "/" + pool.SectionCount + "/" + string.Join(",", said);
        if (key != _productsOf)
        {
            _productsOf = key;
            BreakAll();
            _products = AppliedProduct.Of(pool, said);
        }
        return _products.Any(p => _rates.Of(address, p.Ddi, p.Dosers) != null);
    }

    // A spreader doses its left and its right side by itself.
    private void Record(ImplementPool pool, byte address, AppliedProduct product, IReadOnlyList<Place> places, double speed, IReadOnlyList<(int Element, int Ddi, double Steps)> asked)
    {
        if (product.BySection.Length != places.Count) return;
        var doses = new Dictionary<int, AppliedRecorder.Dose>();
        var at = new AppliedRecorder.Section[places.Count];
        for (int i = 0; i < at.Length; i++)
        {
            var p = places[i];
            var rate = _rates.Of(address, product.Ddi, product.BySection[i]);
            at[i] = new AppliedRecorder.Section
            {
                IsOpen = p.IsOpen && rate != null, Part = rate?.Element ?? -1,
                LeftE = p.Left.Easting, LeftN = p.Left.Northing, RightE = p.Right.Easting, RightN = p.Right.Northing,
            };
            if (rate is not { } r || doses.ContainsKey(r.Element)) continue;
            double? target = null;
            foreach (var a in asked)
                if (a.Ddi == product.Ddi - 1 && (a.Element == r.Element || pool.IsWithin(r.Element, a.Element))) { target = a.Steps / RateUnit.All.First(u => u.Ddi == a.Ddi).Steps; break; }
            doses[r.Element] = new AppliedRecorder.Dose { Name = pool.NameOf(r.Element).Trim('\0', ' '), Ddi = product.Ddi, Rate = r.Value, Target = target };
        }
        RecorderOf(product.Name).Step(_now(), DateTime.UtcNow, at, doses, Math.Abs(speed));
    }

    private AppliedRecorder RecorderOf(string product)
    {
        if (_recorders.TryGetValue(product, out var had)) return had;
        return _recorders[product] = new AppliedRecorder(s =>
        {
            if (_map == null) return;
            s.Product = product;
            _map.Add(s);
            if (!_applied.Contains(product)) _applied.Add(product);
            _isExportDue = true;
            if (product != Product) return;
            if (_seen.Count == 0) See(); else _seen.Add(s);
        });
    }

    private void BreakAll() { foreach (var r in _recorders.Values) r.Break(); }

    // ---- Which product is seen ----

    private List<string> Products => _products.Select(p => p.Name).Concat(_applied).Distinct().ToList();

    // Until the operator chooses: the first that comes out.
    private string Product => _shown ?? _map?.Strips.FirstOrDefault(s => s.Rate > 0)?.Product ?? _products.FirstOrDefault()?.Name ?? "";

    private void See()
    {
        string product = Product;
        _seen.Clear(); _applied.Clear();
        if (_map != null)
        {
            _applied.AddRange(_map.Strips.Select(s => s.Product).Distinct());
            _seen.AddRange(_map.Strips.Where(s => s.Product == product));
        }
        _version++;
        _scaledAt = 0; _scale = default;
        Rescale();
    }

    // The steps follow the rates applied.
    private void Rescale()
    {
        if (_seen.Count == 0 || _seen.Count == _scaledAt || (_scaledAt > 200 && _seen.Count - _scaledAt < _scaledAt / 20)) return;
        _scaledAt = _seen.Count;
        _scaleDdi = _seen[^1].Ddi;
        _scale = AppliedMap.ScaleOf(_seen.Where(s => s.Ddi == _scaleDdi).Select(s => s.Rate));
    }

    // ---- The files ----

    // The work already done here with this implement; without one, the last there was.
    private void Open(string? tool)
    {
        string? path = tool != null ? AppliedMap.PathFor(_folder!, tool) : AppliedMap.Latest(_folder!);
        if (path == null) return;
        Close();
        _tool = tool ?? Path.GetFileNameWithoutExtension(path)[AppliedMap.Current.Length..];
        try { _map = AppliedMap.Read(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _map = new AppliedMap(path); _said = "save"; }
        See();
        // The implement no longer has it: the first one again.
        if (Choices().TryGetValue(_tool, out var chosen) && Products.Contains(chosen)) { _shown = chosen; See(); }
    }

    private Dictionary<string, string> Choices()
    {
        try { if (File.Exists(_choices)) return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_choices)) ?? new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }

    private void Save()
    {
        try { _map?.Save(); if (_said == "save") _said = ""; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _said = "save"; }
    }

    private void Close()
    {
        if (_map != null)
        {
            BreakAll();
            // Its job was deleted: nothing to write any more.
            if (_folder != null && Directory.Exists(_folder)) { Save(); if (_isExportDue) Export(); }
        }
        bool had = _map != null;
        _map = null; _tool = null; _shown = null; _isExportDue = false; _said = "";
        if (had) See();
    }

    private bool Export()
    {
        if (_map == null || _map.Strips.Count == 0) return false;
        BreakAll();
        try
        {
            Shapefile(Path.Combine(Path.GetDirectoryName(_map.FilePath)!, Path.GetFileNameWithoutExtension(_map.FilePath)));
            _isExportDue = false;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    // Products over each other: a file each.
    private void Shapefile(string path)
    {
        var plane = new LocalPlane(_origin, new SharedFieldProperties());
        var each = _map!.Strips.Select(s => s.Product).Distinct().ToList();
        foreach (var product in each)
        {
            var to = each.Count == 1 ? path : path + Between + string.Concat(product.Select(c => char.IsControl(c) || "/\\:*?\"<>|".Contains(c) ? '-' : c));
            _map.WriteShapefile(to, (e, n) => { var w = plane.ConvertGeoCoordToWgs84(new GeoCoord(n, e)); return (w.Longitude, w.Latitude); }, product);
        }
    }

    /// <summary>The operator cleared the worked area, or begins another application: this one is put away under its date.</summary>
    public void PutAway()
    {
        lock (_lock)
        {
            if (_map == null) return;
            BreakAll();
            try
            {
                if (_map.Strips.Count > 0)
                {
                    if (_map.PutAway() is { } kept) Shapefile(Path.Combine(Path.GetDirectoryName(kept)!, Path.GetFileNameWithoutExtension(kept)));
                    RemoveExports();
                }
                _map = new AppliedMap(_map.FilePath);
                _said = "";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _said = "save"; }
            _isExportDue = false;
            See();
        }
    }

    // The shapefiles of a map that isn't there under that name any more.
    private void RemoveExports()
    {
        var name = Path.GetFileNameWithoutExtension(_map!.FilePath);
        foreach (var old in Directory.GetFiles(Path.GetDirectoryName(_map.FilePath)!))
        {
            var its = Path.GetFileNameWithoutExtension(old);
            if (Path.GetExtension(old) != ".txt" && (its == name || its.StartsWith(name + Between, StringComparison.Ordinal))) File.Delete(old);
        }
    }

    public void Command(string cmd, string arg)
    {
        lock (_lock)
        {
            switch (cmd)
            {
                case "applied.new": PutAway(); return;
                case "applied.export": _said = Export() ? "exported" : "noexport"; return;
                case "applied.show" when _tool != null && Products.Contains(arg):
                    _shown = arg;
                    See();
                    var all = Choices();
                    all[_tool] = arg;
                    try { File.WriteAllText(_choices, JsonSerializer.Serialize(all)); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // only for the next time
                    return;
            }
        }
    }

    // ---- For the screens ----

    public string StateJson()
    {
        lock (_lock)
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                w.WriteNumber("version", _version);
                w.WriteNumber("count", _seen.Count);
                w.WriteString("tool", _tool ?? "");
                w.WriteString("product", Product);
                w.WriteStartArray("products");
                foreach (var p in Products) w.WriteStringValue(p);
                w.WriteEndArray();
                w.WriteNumber("ddi", _scaleDdi);
                w.WriteString("unit", LiveRates.Unit(_scaleDdi));
                w.WriteStartObject("scale"); w.WriteNumber("low", _scale.Low); w.WriteNumber("step", _scale.Step); w.WriteNumber("count", _scale.Count); w.WriteEndObject();
                w.WriteStartArray("totals");
                if (_map != null)
                    foreach (var t in Totals())
                    {
                        w.WriteStartObject();
                        w.WriteString("product", t.Product); w.WriteString("unit", LiveRates.Unit(t.Ddi)); w.WriteNumber("ddi", t.Ddi);
                        w.WriteNumber("area", Math.Round(t.Area, 3)); w.WriteNumber("quantity", Math.Round(t.Quantity, 1)); w.WriteNumber("mean", Math.Round(t.Mean, 2));
                        w.WriteEndObject();
                    }
                w.WriteEndArray();
                w.WriteString("said", _said);
                w.WriteString("folder", _map == null ? "" : Path.GetDirectoryName(_map.FilePath));
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }
    }

    // Added up as the strips come: a day's work has thousands.
    private readonly Dictionary<(string, int), AppliedMap.Total> _sums = new();
    private AppliedMap? _sumsOf;
    private int _summed;
    private IEnumerable<AppliedMap.Total> Totals()
    {
        if (_sumsOf != _map) { _sums.Clear(); _summed = 0; _sumsOf = _map; }
        for (; _summed < _map!.Strips.Count; _summed++)
        {
            var s = _map.Strips[_summed];
            if (!_sums.TryGetValue((s.Product, s.Ddi), out var t)) _sums[(s.Product, s.Ddi)] = t = new AppliedMap.Total { Product = s.Product, Ddi = s.Ddi };
            t.Area += s.Area / 10000; t.Quantity += s.Quantity;
            t.Mean = t.Area > 0 ? t.Quantity / (t.Area * 10000) / LiveRates.PerSquareMetre(t.Ddi) : 0;
        }
        return _sums.Values;
    }

    /// <summary>The strips of the product shown, from one on, at most a few thousand: for each its rate, how many sections
    /// (u32, 0x10000 added when the rate is in another unit than the scale's), then eight numbers for each. Before them, the
    /// version and the number of the first. Empty when the version is another one by now.</summary>
    public byte[] Strips(int version, int from)
    {
        lock (_lock)
        {
            if (version != _version || from < 0 || from >= _seen.Count) return Array.Empty<byte>();
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            w.Write(version); w.Write(from);
            for (int i = from; i < _seen.Count && i < from + 4000; i++)
            {
                var s = _seen[i];
                w.Write((float)s.Rate); w.Write((uint)(s.Sections | (s.Ddi == _scaleDdi ? 0 : 0x10000)));
                foreach (float c in s.Corners) w.Write(c);
            }
            return ms.ToArray();
        }
    }
}
