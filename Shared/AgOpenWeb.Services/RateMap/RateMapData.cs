// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;

namespace AgOpenWeb.Services.RateMap;

/// <summary>One zone: its values (one per column, null = none) and its rings, lon/lat pairs. The rings are
/// filled even-odd, so a hole is a ring inside another.</summary>
public sealed record RateZone(double?[] Values, double[][] Rings);

/// <summary>
/// A prescription map as read from its file: zones in WGS84 with their numeric columns. Immutable.
/// <see cref="Place"/> puts it on a field's plane, for finding the zone under the implement.
/// </summary>
public sealed class RateMapData
{
    public const int MaxZones = 100_000, MaxPoints = 3_000_000;

    public string Name { get; }
    public IReadOnlyList<string> Columns { get; }
    public IReadOnlyList<RateZone> Zones { get; }

    public RateMapData(string name, IReadOnlyList<string> columns, IReadOnlyList<RateZone> zones)
    {
        if (zones.Count == 0) throw new RateMapException("empty");
        if (columns.Count == 0) throw new RateMapException("columns");
        if (zones.Count > MaxZones || zones.Sum(z => (long)z.Rings.Sum(r => r.Length / 2)) > MaxPoints)
            throw new RateMapException("toolarge");
        Name = name; Columns = columns; Zones = zones;
    }

    /// <summary>The smallest and largest value of a column; null when it has none.</summary>
    public (double Min, double Max)? Range(int column)
    {
        double min = double.MaxValue, max = double.MinValue;
        foreach (var z in Zones)
            if (z.Values[column] is { } v) { min = Math.Min(min, v); max = Math.Max(max, v); }
        return min <= max ? (min, max) : null;
    }

    /// <summary>The column most likely to be the dose, by its name; the operator can choose another.</summary>
    public int GuessColumn()
    {
        int best = 0, bestScore = int.MinValue;
        for (int i = 0; i < Columns.Count; i++)
        {
            var n = Columns[i].ToLowerInvariant();
            int score = Regex.IsMatch(n, "dose|rate|consigne|target|tgt|presc|modul|apport|qte|quant") ? 10
                : Regex.IsMatch(n, "kg|l_ha|lha|grain|dens|value|valeur|^rx") ? 5
                : Regex.IsMatch(n, "id$|^id|fid|area|surf|shape|perim|leng|zone|num|class|count|x$|y$") ? -10 : 0;
            if (Range(i) is null) score -= 100;
            if (score > bestScore) { best = i; bestScore = score; }
        }
        return best;
    }

    public PlacedRateMap Place(double originLat, double originLon) => new(this, originLat, originLon);

    public void Write(Stream to)
    {
        using var w = new Utf8JsonWriter(to);
        w.WriteStartObject();
        w.WriteNumber("version", 1);
        w.WriteString("name", Name);
        w.WriteStartArray("columns");
        foreach (var c in Columns) w.WriteStringValue(c);
        w.WriteEndArray();
        w.WriteStartArray("zones");
        foreach (var z in Zones)
        {
            w.WriteStartObject();
            w.WriteStartArray("v");
            foreach (var v in z.Values) if (v is { } d) w.WriteNumberValue(d); else w.WriteNullValue();
            w.WriteEndArray();
            w.WriteStartArray("r");
            foreach (var r in z.Rings)
            {
                w.WriteStartArray();
                foreach (var c in r) w.WriteNumberValue(Math.Round(c, 8));
                w.WriteEndArray();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    public static RateMapData Read(Stream from)
    {
        using var doc = JsonDocument.Parse(from);
        var o = doc.RootElement;
        var columns = o.GetProperty("columns").EnumerateArray().Select(c => c.GetString() ?? "").ToList();
        var zones = new List<RateZone>();
        foreach (var z in o.GetProperty("zones").EnumerateArray())
        {
            var values = z.GetProperty("v").EnumerateArray().Select(v => v.ValueKind == JsonValueKind.Number ? v.GetDouble() : (double?)null).ToArray();
            if (values.Length != columns.Count) throw new InvalidDataException("rate map: a zone's values");
            zones.Add(new RateZone(values, z.GetProperty("r").EnumerateArray().Select(r => r.EnumerateArray().Select(c => c.GetDouble()).ToArray()).ToArray()));
        }
        return new RateMapData(o.GetProperty("name").GetString() ?? "", columns, zones);
    }
}

/// <summary>The map on a field's plane (metres east and north of its origin). Immutable but for the last
/// zone found, which is only a hint; used by one thread at a time (the service's lock).</summary>
public sealed class PlacedRateMap
{
    private readonly double[][][] _rings; // zone, ring, e/n pairs
    private readonly (double E0, double N0, double E1, double N1)[] _box;
    private int _last = -1;

    public RateMapData Data { get; }
    public double[][] Rings(int zone) => _rings[zone];

    internal PlacedRateMap(RateMapData data, double originLat, double originLon)
    {
        Data = data;
        var plane = new LocalPlane(new Wgs84(originLat, originLon), new SharedFieldProperties());
        _rings = new double[data.Zones.Count][][];
        _box = new (double, double, double, double)[data.Zones.Count];
        for (int z = 0; z < _rings.Length; z++)
        {
            double e0 = double.MaxValue, n0 = double.MaxValue, e1 = double.MinValue, n1 = double.MinValue;
            _rings[z] = data.Zones[z].Rings.Select(r =>
            {
                var p = new double[r.Length];
                for (int i = 0; i + 1 < r.Length; i += 2)
                {
                    var c = plane.ConvertWgs84ToGeoCoord(new Wgs84(r[i + 1], r[i]));
                    p[i] = c.Easting; p[i + 1] = c.Northing;
                    e0 = Math.Min(e0, c.Easting); e1 = Math.Max(e1, c.Easting);
                    n0 = Math.Min(n0, c.Northing); n1 = Math.Max(n1, c.Northing);
                }
                return p;
            }).ToArray();
            _box[z] = (e0, n0, e1, n1);
        }
    }

    /// <summary>How far the map is from the field's origin, in metres (0 when it covers it).</summary>
    public double DistanceFromOrigin()
    {
        double e0 = _box.Min(b => b.E0), n0 = _box.Min(b => b.N0), e1 = _box.Max(b => b.E1), n1 = _box.Max(b => b.N1);
        double de = Math.Max(0, Math.Max(e0, -e1)), dn = Math.Max(0, Math.Max(n0, -n1));
        return Math.Sqrt(de * de + dn * dn);
    }

    /// <summary>The zone at a point, or -1. Where zones overlap, the one it was in, else the first.</summary>
    public int ZoneAt(double e, double n)
    {
        if (_last >= 0 && Contains(_last, e, n)) return _last;
        for (int z = 0; z < _rings.Length; z++)
            if (Contains(z, e, n)) return _last = z;
        return _last = -1;
    }

    private bool Contains(int z, double e, double n)
    {
        var b = _box[z];
        if (e < b.E0 || e > b.E1 || n < b.N0 || n > b.N1) return false;
        bool inside = false;
        foreach (var r in _rings[z])
            for (int i = 0, j = r.Length - 2; i + 1 < r.Length; j = i, i += 2)
                if (r[i + 1] > n != r[j + 1] > n && e < (r[j] - r[i]) * (n - r[i + 1]) / (r[j + 1] - r[i + 1]) + r[i])
                    inside = !inside;
        return inside;
    }

    /// <summary>The zones for the page to draw: one column's value and the rings, in field metres.</summary>
    public string ZonesJson(int column)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartArray();
            for (int z = 0; z < _rings.Length; z++)
            {
                w.WriteStartObject();
                if (Data.Zones[z].Values[column] is { } v) w.WriteNumber("v", v); else w.WriteNull("v");
                w.WriteStartArray("r");
                foreach (var r in _rings[z])
                {
                    w.WriteStartArray();
                    foreach (var c in r) w.WriteNumberValue(Math.Round(c, 2));
                    w.WriteEndArray();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        return System.Text.Encoding.UTF8.GetString(ms.ToArray());
    }
}
