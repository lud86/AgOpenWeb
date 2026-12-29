// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AgOpenWeb.Models.Configuration;

namespace AgOpenWeb.Services.Isobus;

/// <summary>
/// The implement as an AgOpenWeb tool (lud86 fork), worked out from its own description. AgOpenWeb's sections lie side
/// by side from left to right, each strip of ground once. An implement with several products has a row of sections for
/// each, one over the other: the strips are then cut at every section's edge, and <see cref="Map"/> says which strips
/// switch each of the implement's sections. No state.
/// </summary>
public sealed class ImplementLayout
{
    public const string NoteWidth = "width", NoteHitch = "hitch", NoteLength = "length", NoteMany = "many";
    private const double Same = 0.10; // m: edges closer than this are one (the narrowest section the app takes)

    /// <summary>Strip widths in m, left to right.</summary>
    public IReadOnlyList<double> Widths { get; private init; } = Array.Empty<double>();
    /// <summary>The middle's distance from the tractor's line, + right.</summary>
    public double Offset { get; private init; }
    /// <summary>"rear", "front" or "trailing".</summary>
    public string Mount { get; private init; } = "rear";
    public int Connector { get; private init; }
    public double FromHitch { get; private init; }
    public double TrailingHitch { get; private init; } = 2.5;
    public double ToolToPivot { get; private init; }
    /// <summary>For each of the implement's sections the strips that switch it; null when they are the same, in order.</summary>
    public ulong[]? Map { get; private init; }
    /// <summary>What the implement didn't say, for the operator to check.</summary>
    public IReadOnlyList<string> Notes { get; private init; } = Array.Empty<string>();

    public double Width => Widths.Sum();

    /// <summary>Changes when the implement's description would make another tool.</summary>
    public string Stamp => string.Create(CultureInfo.InvariantCulture,
        $"{string.Join(',', Widths.Select(w => w.ToString("F2", CultureInfo.InvariantCulture)))}/{Offset:F2}/{Mount}/{Connector}/{FromHitch:F2}/{TrailingHitch:F2}/{ToolToPivot:F2}");

    /// <param name="pool">The implement's description.</param>
    /// <param name="total">The width in m that the implement told the task controller, for one whose description has none
    /// (a spreader: its width is a setting); shared out over the sections that don't say theirs.</param>
    public static ImplementLayout From(ImplementPool pool, double? total = null)
    {
        var notes = new List<string>();
        var booms = pool.Booms.Where(b => b.Sections.Count > 0).ToList();
        // Several booms and not one says where it is: a spreader's or sprayer's left and right halves, one beside the
        // other. Rows that lie over each other (products) have to say so.
        if (booms.Count > 1 && booms.All(b => b.Y == null && b.Sections.All(s => s.Y == null)))
        {
            booms = new() { new PoolBoom(booms[0].Name, booms[0].X, null, booms.All(b => b.Width != null) ? booms.Sum(b => b.Width) : null,
                booms.SelectMany(b => b.Sections).ToList()) };
        }
        if (booms.Count == 1 && total is > 0 and < 200 && booms[0].Width == null && booms[0].Sections.All(s => s.Width == null))
            booms[0] = booms[0] with { Width = (int)Math.Round(total.Value * 1000) };
        var rows = booms.Select(b => Row(b, notes)).ToList();
        var main = booms.OrderByDescending(b => b.Sections.Count).FirstOrDefault() ?? pool.Booms.FirstOrDefault(b => b.Width != null);

        List<double> edges;
        if (rows.Count > 0) edges = Edges(rows.SelectMany(r => r));
        else
        {
            // No sections (a spreader without them): one, as wide as it says.
            double w = (main?.Width ?? 0) / 1000.0, y = (main?.Y ?? 0) / 1000.0;
            if (w < Same) { w = 3; notes.Add(NoteWidth); }
            edges = new() { y - w / 2, y + w / 2 };
        }
        if (edges.Count - 1 > ToolConfig.MaxSections)
        {
            notes.Add(NoteMany);
            edges = Edges(rows.OrderByDescending(r => r.Count).First());
            if (edges.Count - 1 > ToolConfig.MaxSections) edges = edges.Take(ToolConfig.MaxSections + 1).ToList();
        }
        var widths = Enumerable.Range(0, edges.Count - 1).Select(i => Cm(edges[i + 1] - edges[i])).ToList();

        var map = new List<ulong>();
        foreach (var (left, right) in rows.SelectMany(r => r).Take(64))
        {
            ulong strips = 0;
            int nearest = 0; double best = double.MaxValue, middle = (left + right) / 2;
            for (int i = 0; i < widths.Count; i++)
            {
                double at = (edges[i] + edges[i + 1]) / 2;
                if (at > left && at < right) strips |= 1UL << i;
                if (Math.Abs(at - middle) < best) { best = Math.Abs(at - middle); nearest = i; }
            }
            map.Add(strips != 0 ? strips : 1UL << nearest);
        }
        bool same = map.Count == 0 || (map.Count == widths.Count && map.Select((m, i) => m == 1UL << i).All(x => x));

        // Along the tractor: + ahead, from the implement's own reference point.
        double? work = (main?.Sections.Select(s => s.X).FirstOrDefault(x => x != null) ?? main?.X) / 1000.0;
        double hitch = (pool.ConnectorX ?? 0) / 1000.0;
        double behind = hitch - (work ?? hitch);
        int connector = pool.Connector is > 0 and <= 10 ? pool.Connector : 0;
        // 3 = three-point mounted, 9 = on the chassis; the others are towed. Not said: taken as mounted, to be checked.
        // Not said, but its coupling is metres ahead of its reference point: that point is an axle (a sprayer with a Müller
        // computer says type 0, and 5.15 m). A mounted implement measures from its coupling.
        bool isAxle = connector == 0 && hitch > 1.5 && behind > -0.3;
        string mount = behind < -0.3 ? "front" : !isAxle && connector is (0 or 3 or 9) ? "rear" : "trailing";
        if (connector == 0) notes.Add(NoteHitch);
        double trailing = 2.5, pivot = 0;
        if (mount == "trailing")
        {
            // A towed implement measures from its axle when its coupling is ahead of that point.
            if (hitch > 0.1) { trailing = hitch; pivot = -(work ?? 0); }
            else if (behind > 0.1) trailing = behind;
            else notes.Add(NoteLength);
        }
        else if (work == null) notes.Add(NoteLength);

        return new ImplementLayout
        {
            Widths = widths,
            Offset = Cm(Math.Clamp((edges[0] + edges[^1]) / 2, -25, 25)),
            Mount = mount,
            Connector = connector,
            FromHitch = mount == "trailing" ? 0 : Cm(Math.Clamp(Math.Abs(behind) < 0.005 ? 0 : mount == "front" ? -behind : behind, -10, 30)),
            TrailingHitch = Cm(Math.Clamp(trailing, 0.1, 30)),
            ToolToPivot = Cm(Math.Clamp(pivot, -20, 20)),
            Map = same ? null : map.ToArray(),
            Notes = notes.Distinct().ToList(),
        };
    }

    /// <summary>Puts the implement's geometry in a tool; its other settings (delays, U-turns, relays) stay.</summary>
    public void ApplyTo(ConfigurationStore store)
    {
        var t = store.Tool;
        t.SetToolType(Mount);
        t.HitchType = Connector;
        t.Width = Width;
        t.Offset = Offset;
        t.WorkingPointFromHitch = FromHitch;
        t.TrailingHitchLength = TrailingHitch;
        t.TrailingToolToPivotLength = ToolToPivot;
        t.DefaultSectionWidth = Math.Clamp(Math.Round(Widths[0] * 100), 10, 1000);
        t.IsSectionsNotZones = true;
        store.NumSections = Widths.Count;
        for (int i = 0; i < Widths.Count; i++) t.SetSectionWidth(i, Math.Round(Widths[i] * 100, 1));
        var positions = new double[ToolConfig.MaxSections + 1];
        double at = Offset - Width / 2;
        for (int i = 0; i <= Widths.Count; i++) { positions[i] = at; if (i < Widths.Count) at += Widths[i]; }
        store.SectionPositions = positions;
    }

    private static double Cm(double m) => Math.Round(m, 2);

    // A boom's sections as left and right edges in m.
    private static List<(double Left, double Right)> Row(PoolBoom b, List<string> notes)
    {
        int n = b.Sections.Count;
        var widths = b.Sections.Select(s => s.Width / 1000.0).ToArray();
        if (widths.Any(w => w == null))
        {
            double each = b.Width is int all ? all / 1000.0 / n : 1;
            if (b.Width == null) notes.Add(NoteWidth);
            for (int i = 0; i < n; i++) widths[i] ??= each;
        }
        bool placed = b.Sections.All(s => s.Y != null) && b.Sections.Select(s => s.Y).Distinct().Count() == n;
        if (placed) return b.Sections.Select((s, i) => (s.Y!.Value / 1000.0 - widths[i]!.Value / 2, s.Y.Value / 1000.0 + widths[i]!.Value / 2)).ToList();
        // No place said: side by side in their order, round the boom's middle.
        double at = (b.Y ?? 0) / 1000.0 - widths.Sum(w => w!.Value) / 2;
        return widths.Select(w => { var s = (at, at + w!.Value); at += w.Value; return s; }).ToList();
    }

    private static List<double> Edges(IEnumerable<(double Left, double Right)> sections)
    {
        var all = sections.SelectMany(s => new[] { s.Left, s.Right }).OrderBy(x => x).ToList();
        var edges = new List<double> { all[0] };
        foreach (double e in all) if (e - edges[^1] >= Same - 1e-6) edges.Add(e);
        // The outer edge is the implement's, not the last one far enough from its neighbour.
        if (edges.Count > 1) edges[^1] = Math.Max(edges[^1], all[^1]); else edges.Add(edges[0] + Same);
        return edges;
    }
}
