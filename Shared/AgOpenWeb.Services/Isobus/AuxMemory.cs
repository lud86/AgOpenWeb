// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace AgOpenWeb.Services.Isobus;

/// <summary>
/// The joystick assignments (AUX-N, lud86 fork) the operator made, for each implement and joystick, given back each time
/// both are there and the implement hasn't asked for its own. By the standard an implement remembers them itself; not all do.
/// </summary>
public sealed class AuxMemory
{
    private const int WaitMs = 3000, RetryMs = 10000;

    public sealed class Item
    {
        public ulong Implement, Unit;
        public ushort Function, Input;
        internal long Since = -1, Tried = long.MinValue / 2;
    }

    private readonly string _file;
    private readonly List<Item> _items = new();

    public AuxMemory(string file)
    {
        _file = file;
        try
        {
            if (!File.Exists(file)) return;
            foreach (var p in File.ReadAllLines(file).Select(l => l.Split('\t')).Where(p => p.Length == 4))
                if (TryName(p[0], out ulong implement) && ushort.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out ushort function)
                    && TryName(p[2], out ulong unit) && ushort.TryParse(p[3], NumberStyles.None, CultureInfo.InvariantCulture, out ushort input))
                    _items.Add(new Item { Implement = implement, Function = function, Unit = unit, Input = input });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public IReadOnlyList<Item> Items => _items;

    public static bool TryName(string? hex, out ulong name) => ulong.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out name);
    private static ulong Name(JsonElement e, string key) => TryName(e.GetProperty(key).GetString(), out ulong name) ? name : 0;

    /// <summary>The operator's choice; unit 0: none for this function. False: not written to disk.</summary>
    public bool Set(ulong implement, ushort function, ulong unit, ushort input)
    {
        _items.RemoveAll(i => i.Implement == implement && i.Function == function);
        if (unit != 0) _items.Add(new Item { Implement = implement, Function = function, Unit = unit, Input = input });
        try
        {
            File.WriteAllLines(_file, _items.Select(i => string.Create(CultureInfo.InvariantCulture, $"{i.Implement:X16}\t{i.Function}\t{i.Unit:X16}\t{i.Input}")));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>What to assign now, from the terminal's last "aux" message. Twice a second.</summary>
    public List<Item> Due(JsonElement? message, long now)
    {
        var due = new List<Item>();
        if (message is not { } aux || aux.GetProperty("learn").GetBoolean()) return due;
        foreach (var item in _items)
        {
            bool there = aux.GetProperty("units").EnumerateArray().Any(u => u.GetProperty("ready").GetBoolean() && Name(u, "name") == item.Unit
                    && u.GetProperty("inputs").EnumerateArray().Any(i => i.GetProperty("o").GetInt32() == item.Input))
                && aux.GetProperty("functions").EnumerateArray().Any(f => Name(f, "ws") == item.Implement && f.GetProperty("o").GetInt32() == item.Function);
            // Assigned already, by the implement's own memory or by this one: whatever it is, it stays.
            bool assigned = aux.GetProperty("assigned").EnumerateArray().Any(a => Name(a, "ws") == item.Implement && a.GetProperty("o").GetInt32() == item.Function
                && a.GetProperty("state").GetString() != "refused");
            if (!there) { item.Since = -1; continue; }
            if (item.Since < 0) item.Since = now;
            if (assigned || now - item.Since < WaitMs || now - item.Tried < RetryMs) continue;
            item.Tried = now;
            due.Add(item);
        }
        return due;
    }
}
