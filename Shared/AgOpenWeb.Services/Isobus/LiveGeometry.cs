// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace AgOpenWeb.Services.Isobus;

/// <summary>
/// What an implement says of its sections while it is connected (lud86 fork), overheard on the bus: ISO 11783-10 process
/// data (PGN 0xCB00, command 3 "value") for the offsets ahead (DDI 134) and to the side (135) and the width (67) of its
/// elements. A spreader has none of them in its description: they come with the fertiliser chosen in it, and change with
/// it. The task controller asks for them; this only listens. Who an address is comes from its address claim.
/// Threads: written by the bus link's thread, read by <see cref="IsobusToolService"/>'s timer, under one lock.
/// </summary>
public sealed class LiveGeometry
{
    private const int OffsetX = 134, OffsetY = 135, Width = 67, OnTime = 205, OffTime = 206;
    // An Amazone spreader's switching points on its terminal page, kept like process data of an element that can't exist.
    private const int OnPoint = 347, OffPoint = 348, ScreenElement = 0xFFF;

    /// <summary>The app's own: heard by the terminal's service.</summary>
    public static LiveGeometry Shared { get; } = new();

    private readonly Func<long> _now;
    private long _changed = long.MinValue / 2;
    public LiveGeometry(Func<long>? now = null) => _now = now ?? (() => Environment.TickCount64);

    /// <summary>Nothing changed for a moment: an implement says its sections one by one, 0.2 s for sixteen.</summary>
    public bool Quiet => QuietFor(300);
    public bool QuietFor(int ms) { lock (_lock) return _now() - _changed > ms; }

    private readonly object _lock = new();
    private readonly Dictionary<ulong, byte> _addresses = new();
    private readonly Dictionary<(byte Address, int Element, int Ddi), int> _values = new();

    /// <summary>A frame that came from the bus.</summary>
    public void Heard(uint id, ReadOnlySpan<byte> data, bool extended)
    {
        if (!extended || data.Length != 8) return;
        int pf = (int)(id >> 16) & 0xFF;
        byte from = (byte)id;
        if (pf == 0xCB)
        {
            if ((data[0] & 0x0F) != 3) return;
            int ddi = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
            if (ddi is not (OffsetX or OffsetY or Width or OnTime or OffTime)) return;
            int value = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
            // Some send a negative offset as 16 bits without the sign (as the task controller reads it).
            if (ddi is OffsetX or OffsetY && value is >= 0x8000 and <= 0xFFFF) value = (short)value;
            Keep((from, data[0] >> 4 | data[1] << 4, ddi), value);
        }
        // The implement changes a number on its terminal page (ISO 11783-6, change numeric value).
        else if (pf == 0xE7 && data[0] == 0xA8)
        {
            int number = BinaryPrimitives.ReadUInt16LittleEndian(data[1..]);
            if (number is OnPoint or OffPoint) Keep((from, ScreenElement, number), BinaryPrimitives.ReadInt32LittleEndian(data[4..]));
        }
        else if (pf == 0xEE && from < 254)
        {
            ulong name = BinaryPrimitives.ReadUInt64LittleEndian(data);
            lock (_lock)
            {
                if (_addresses.TryGetValue(name, out var had) && had == from) return;
                // Another implement at this address: what was said from it is no longer true.
                foreach (var other in _addresses.Where(a => a.Value == from).Select(a => a.Key).ToList()) _addresses.Remove(other);
                foreach (var k in _values.Keys.Where(k => k.Address == from).ToList()) _values.Remove(k);
                _addresses[name] = from;
            }
        }
    }

    private void Keep((byte, int, int) key, int value)
    {
        lock (_lock)
        {
            if (_values.TryGetValue(key, out int had) && had == value) return;
            _values[key] = value;
            _changed = _now();
        }
    }

    /// <summary>The implement with this ISOBUS NAME claimed an address.</summary>
    public bool IsThere(ulong name) { lock (_lock) return _addresses.ContainsKey(name); }

    /// <summary>Where a spreader opens and closes, m behind the coupling.</summary>
    public readonly record struct Lines(double On, double Off);

    // m from the lower links to an Amazone ZA-TS's discs.
    private const double Discs = 0.75;

    /// <summary>The line furthest behind (m behind the coupling), as the implement says it to the task controller. It doesn't
    /// say there which one opens. Null: not said.</summary>
    public double? Furthest(ImplementPool pool)
    {
        lock (_lock)
        {
            if (Address(pool) is not { } at) return null;
            var sections = pool.Booms.SelectMany(b => b.Sections).Select(s => s.Number).Append(pool.ConnectorNumber).ToHashSet();
            var booms = _values.Where(v => v.Key.Address == at && v.Key.Ddi == OffsetX && !sections.Contains(v.Key.Element)).ToList();
            // The one that says the times too is the whole boom: its halves may still have the fertiliser before.
            var whole = booms.Where(b => _values.ContainsKey((at, b.Key.Element, OnTime))).ToList();
            var said = (whole.Count > 0 ? whole : booms).Select(b => b.Value).Distinct().ToList();
            return said.Count == 1 ? -said[0] / 1000.0 : null;
        }
    }

    /// <summary>The opening and closing lines of an Amazone spreader, from the switching points of its fertiliser: these are
    /// counted from the edge of the ground already spread, half a working width from the middle of that pass. Null while it
    /// hasn't said them, or when they aren't of the fertiliser in use (<see cref="Agree"/>).</summary>
    public Lines? SwitchLines(ImplementPool pool, double width)
    {
        lock (_lock)
        {
            if (Address(pool) is not { } at || !_values.TryGetValue((at, ScreenElement, OnPoint), out int on)
                || !_values.TryGetValue((at, ScreenElement, OffPoint), out int off)) return null;
            var lines = new Lines(Math.Round(on / 10.0 - width / 2 + Discs, 3), Math.Round(width / 2 - (off - 1000) / 10.0 + Discs, 3));
            return Agree(lines, Furthest(pool), Delays(pool)) ? lines : null;
        }
    }

    // For a terminal that works with one line a ZA-TS lengthens the time of the line further ahead by what it takes to drive
    // from one to the other at 12 km/h. Four fertilisers: 0, 1, 4 and 4 m, for 0, 0.3, 1.2 and 1.2 s.
    private const double TimedSpeed = 12 / 3.6;

    // How far the opening line lies ahead of the closing one, m.
    private static double Between((double On, double Off) times) => Math.Round((times.On - times.Off) * TimedSpeed, 2);

    /// <summary>The same two lines from what it says to the task controller alone, whichever page it shows: the line furthest
    /// behind and the times. Its working length (DDI 226) isn't used: with it, on 31/12/2026, only a fertiliser with both
    /// lines at the same place was taken.</summary>
    public Lines? TimedLines(ImplementPool pool)
    {
        // Only known of this spreader: another implement's times are what its sections take, whatever lies between them.
        if (!pool.Designator.Contains("ZA-TS", StringComparison.OrdinalIgnoreCase)) return null;
        lock (_lock)
        {
            if (Furthest(pool) is not { } far || Delays(pool) is not { } times || times.On + times.Off <= 0) return null;
            double between = Between(times);
            if (Math.Abs(between) > 15) return null;
            return new Lines(Math.Round(far - Math.Max(0, between), 3), Math.Round(far + Math.Min(0, between), 3));
        }
    }

    /// <summary>The lines are of the fertiliser in use: they give the line it says, and go with its times when it says them.</summary>
    public static bool Agree(Lines lines, double? furthest, (double On, double Off)? times) =>
        furthest is { } f && Math.Abs(Math.Max(lines.On, lines.Off) - f) < 0.06
        && (times is not { } t || Math.Abs(lines.Off - lines.On - Between(t)) <= Math.Max(0.5, 0.25 * Math.Abs(lines.On - lines.Off)));

    /// <summary>The time in s its sections take to open and to close, as it says; null while it hasn't.</summary>
    public (double On, double Off)? Delays(ImplementPool pool)
    {
        lock (_lock)
        {
            if (Address(pool) is not { } at) return null;
            int? Of(int ddi) => _values.Where(v => v.Key.Address == at && v.Key.Ddi == ddi).Select(v => (int?)v.Value).FirstOrDefault();
            return Of(OnTime) is int on and >= 0 and < 20000 && Of(OffTime) is int off and >= 0 and < 20000 ? (on / 1000.0, off / 1000.0) : null;
        }
    }

    /// <summary>Its address on the bus; null while it isn't known.</summary>
    public byte? AddressOf(ImplementPool pool) { lock (_lock) return Address(pool); }

    // Its claim came before the app listened: then the one address that speaks of its first section.
    private byte? Address(ImplementPool pool)
    {
        if (_addresses.TryGetValue(pool.Name, out byte at)) return at;
        if (pool.Booms.SelectMany(b => b.Sections).FirstOrDefault() is not { } first) return null;
        var speak = _values.Keys.Where(k => k.Element == first.Number && k.Ddi == OffsetX).Select(k => k.Address).Distinct().ToList();
        return speak.Count == 1 ? speak[0] : null;
    }

    /// <summary>The implement's sections with what it said since; null while it hasn't said every section's place ahead.</summary>
    public ImplementPool? Of(ImplementPool pool)
    {
        lock (_lock)
        {
            if (!pool.Booms.Any(b => b.Sections.Count > 0) || Address(pool) is not { } at) return null;
            int? Value(int element, int ddi) => _values.TryGetValue((at, element, ddi), out int v) ? v : null;
            var booms = pool.Booms.Select(b => b with
            {
                Sections = b.Sections.Select(s => new PoolSection(Value(s.Number, OffsetX), Value(s.Number, OffsetY) ?? s.Y,
                    Value(s.Number, Width) is int w and > 0 ? w : s.Width, s.Number)).ToList(),
            }).ToList();
            if (booms.Any(b => b.Sections.Any(s => s.X is null or < -60000 or > 60000))) return null;
            return pool with { Booms = booms, ConnectorX = Value(pool.ConnectorNumber, OffsetX) ?? pool.ConnectorX };
        }
    }
}
