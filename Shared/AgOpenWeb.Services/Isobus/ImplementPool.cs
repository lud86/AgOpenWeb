// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace AgOpenWeb.Services.Isobus;

/// <summary>One section as the implement describes it, in mm; null where it doesn't say.</summary>
/// <param name="Number">Its device element number, as in process data.</param>
public sealed record PoolSection(int? X, int? Y, int? Width, int Number = 0);

/// <summary>A part of the implement with its sections (a boom, a row of coulters, one product's metering).</summary>
public sealed record PoolBoom(string Name, int? X, int? Y, int? Width, IReadOnlyList<PoolSection> Sections);

/// <summary>
/// What an ISOBUS implement says of itself (lud86 fork): the device descriptor object pool, ISO 11783-10 annex A, as
/// AOG-TaskController keeps it on disk. The booms and their sections are in the task controller's own order
/// (AgIsoStack <c>get_implement_geometry</c>), so section n here is bit n of PGN 229. Read only, no state.
/// </summary>
public sealed record ImplementPool(ulong Name, string Designator, int Connector, int? ConnectorX, IReadOnlyList<PoolBoom> Booms, int ConnectorNumber = -1)
{
    private const int TypeFunction = 2, TypeSection = 4, TypeConnector = 6;
    private const int OffsetX = 134, OffsetY = 135, ActualWidth = 67, DefaultWidth = 68, MaximumWidth = 70, ConnectorType = 157;

    public int SectionCount => Booms.Sum(b => b.Sections.Count);

    // ---- Any of its elements, by number ----

    private IReadOnlyList<Element> Elements { get; init; } = Array.Empty<Element>();
    private Element? Find(int number) => Elements.FirstOrDefault(e => e.Number == number);
    private Element? ParentOf(Element e) => e.Parent == 0 || e.Parent == e.Id ? null : Elements.FirstOrDefault(o => o.Id == e.Parent);
    public bool Knows(int number) => Find(number) != null;
    public string NameOf(int number) => Find(number)?.Name ?? "";
    /// <summary>Its place in the description.</summary>
    public int OrderOf(int number) { for (int i = 0; i < Elements.Count; i++) if (Elements[i].Number == number) return i; return int.MaxValue; }
    public int DepthOf(int number) { int n = 0; for (var e = Find(number); e != null && n < 20; e = ParentOf(e)) n++; return n; }
    /// <summary>It is a part, however far down, of the other.</summary>
    public bool IsWithin(int number, int of)
    {
        var e = Find(number);
        for (int n = 0; e != null && n < 20; n++) { e = ParentOf(e); if (e != null && e.Number == of) return true; }
        return false;
    }
    /// <summary>The sections an element works for, by their order in the booms: its own, or, for a bin or anything else
    /// without sections, those of what it is a part of. An implement without sections counts as one.</summary>
    public IReadOnlyList<int> Covers(int number)
    {
        if (SectionCount == 0) return new[] { 0 };
        var all = Booms.SelectMany(b => b.Sections).Select(s => s.Number).ToList();
        var e = Find(number);
        for (int n = 0; e != null && n < 20; e = ParentOf(e), n++)
        {
            var its = Enumerable.Range(0, all.Count).Where(i => all[i] == e.Number || IsWithin(all[i], e.Number)).ToList();
            if (its.Count > 0 || e.Type == TypeSection) return its;
        }
        return Array.Empty<int>();
    }

    private sealed record Element(int Id, int Type, string Name, int Number, int Parent, int[] Children);

    /// <exception cref="InvalidDataException">Not a pool, or one cut short.</exception>
    public static ImplementPool Parse(ReadOnlySpan<byte> b)
    {
        ulong name = 0;
        string designator = "";
        bool device = false;
        var elements = new List<Element>();
        var properties = new Dictionary<int, (int Ddi, int Value)>();
        while (b.Length > 0)
        {
            if (b.Length < 7) throw Bad();
            int id = U16(b, 3), size;
            if (Tag(b, "DVC"))
            {
                designator = Text(b, 5, out int at);
                Text(b, at, out at);                       // software version
                if (b.Length < at + 8) throw Bad();
                name = BinaryPrimitives.ReadUInt64LittleEndian(b[at..]);
                Text(b, at + 8, out at);                   // serial number
                size = at + 14;                            // structure and localisation labels
                // Version 4 adds a label with its length; version 3 goes straight on to the next object.
                if (b.Length > size && !AnyTag(b[size..])) size += 1 + b[size];
                device = true;
            }
            else if (Tag(b, "DET"))
            {
                var text = Text(b, 6, out int at);
                if (b.Length < at + 6) throw Bad();
                int parent = U16(b, at + 2), n = U16(b, at + 4);
                size = at + 6 + 2 * n;
                if (b.Length < size) throw Bad();
                var children = new int[n];
                for (int i = 0; i < n; i++) children[i] = U16(b, at + 6 + 2 * i);
                elements.Add(new Element(id, b[5], text, U16(b, at), parent, children));
            }
            else if (Tag(b, "DPT"))
            {
                if (b.Length < 12) throw Bad();
                properties[id] = (U16(b, 5), BinaryPrimitives.ReadInt32LittleEndian(b[7..]));
                size = 14 + b[11];
            }
            else if (Tag(b, "DPD")) { if (b.Length < 10) throw Bad(); size = 12 + b[9]; }
            else if (Tag(b, "DVP")) { if (b.Length < 15) throw Bad(); size = 15 + b[14]; }
            else throw Bad();
            if (b.Length < size) throw Bad();
            b = b[size..];
        }
        if (!device) throw Bad();

        int? Value(Element e, params int[] ddis)
        {
            foreach (int ddi in ddis)
                foreach (int child in e.Children)
                    if (properties.TryGetValue(child, out var p) && p.Ddi == ddi) return p.Value;
            return null;
        }
        int? Width(Element e) => Value(e, ActualWidth, DefaultWidth, MaximumWidth) is int w and > 0 ? w : null;
        List<PoolSection> Sections(Element e) => elements.Where(s => s.Type == TypeSection && s.Parent == e.Id)
            .Select(s => new PoolSection(Value(s, OffsetX), Value(s, OffsetY), Width(s), s.Number)).ToList();
        PoolBoom Boom(Element e) => new(e.Name, Value(e, OffsetX), Value(e, OffsetY), Width(e), Sections(e));

        var booms = new List<PoolBoom>();
        var root = elements.FirstOrDefault(e => e.Parent == 0 && e.Id != 0);
        if (root != null)
        {
            var functions = elements.Where(e => e.Type == TypeFunction && e.Parent == root.Id).ToList();
            foreach (var f in functions)
            {
                // Functions under a function hold the sections; the task controller then leaves the outer one's own aside.
                var inner = elements.Where(e => e.Type == TypeFunction && e.Parent == f.Id).ToList();
                if (inner.Count == 0) booms.Add(Boom(f)); else booms.AddRange(inner.Select(Boom));
            }
            if (functions.Count == 0) booms.Add(Boom(root));
        }
        var connector = elements.FirstOrDefault(e => e.Type == TypeConnector);
        int kind = 0;
        foreach (var e in elements) if (Value(e, ConnectorType) is int c) { kind = c; break; }
        return new ImplementPool(name, designator.Trim('\0', ' '), kind, connector == null ? null : Value(connector, OffsetX), booms, connector?.Number ?? -1) { Elements = elements };
    }

    private static InvalidDataException Bad() => new("Not an implement description");
    private static int U16(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt16LittleEndian(b[at..]);
    private static bool Tag(ReadOnlySpan<byte> b, string tag) => b.Length >= 3 && b[0] == tag[0] && b[1] == tag[1] && b[2] == tag[2];
    private static bool AnyTag(ReadOnlySpan<byte> b) => Tag(b, "DET") || Tag(b, "DPT") || Tag(b, "DPD") || Tag(b, "DVP");

    private static string Text(ReadOnlySpan<byte> b, int at, out int next)
    {
        if (b.Length <= at || b.Length < at + 1 + b[at]) throw Bad();
        next = at + 1 + b[at];
        return Encoding.UTF8.GetString(b[(at + 1)..next]);
    }
}
