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
    private const int OffsetX = 134, OffsetY = 135, Width = 67;

    /// <summary>The app's own: heard by the terminal's service.</summary>
    public static LiveGeometry Shared { get; } = new();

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
            if (ddi is not (OffsetX or OffsetY or Width)) return;
            int value = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
            // Some send a negative offset as 16 bits without the sign (as the task controller reads it).
            if (ddi != Width && value is >= 0x8000 and <= 0xFFFF) value = (short)value;
            lock (_lock) _values[(from, data[0] >> 4 | data[1] << 4, ddi)] = value;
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

    /// <summary>The implement's sections with what it said since; null while it hasn't said every section's place ahead.</summary>
    public ImplementPool? Of(ImplementPool pool)
    {
        lock (_lock)
        {
            var first = pool.Booms.SelectMany(b => b.Sections).FirstOrDefault();
            if (first == null) return null;
            // Its claim came before the app listened: then the one address that speaks of its first section.
            if (!_addresses.TryGetValue(pool.Name, out byte at))
            {
                var speak = _values.Keys.Where(k => k.Element == first.Number && k.Ddi == OffsetX).Select(k => k.Address).Distinct().ToList();
                if (speak.Count != 1) return null;
                at = speak[0];
            }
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
