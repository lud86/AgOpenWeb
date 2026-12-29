// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

#nullable disable // shared with the AgOpenGPS version of this fork

using System;
using System.Collections.Generic;
using System.Linq;

namespace AgOpenWeb.Services.Isobus
{
    /// <summary>
    /// The rates implements say they apply, overheard on the bus: ISO 11783-10 process data, actual volume (DDI 2), mass
    /// (7) and count (12) per area. They come about once a second for as long as a task controller measures them, whether
    /// a map gives the rate or not.
    /// </summary>
    public sealed class LiveRates
    {
        /// <summary>ms after which a rate no longer counts.</summary>
        public const int FreshMs = 3000;
        private const int SettleMs = 2500;

        public struct Rate { public int Ddi, Element; public double Value; }

        private struct Entry { public int Address, Element, Ddi, Value; public long At; }

        private readonly Func<long> _now;
        private readonly object _lock = new object();
        private readonly Dictionary<long, Entry> _entries = new Dictionary<long, Entry>();
        private readonly Dictionary<int, HashSet<(int Element, int Ddi)>> _said = new Dictionary<int, HashSet<(int, int)>>();
        private readonly Dictionary<int, long> _saidAt = new Dictionary<int, long>();

        /// <summary>Filled by the terminal's link.</summary>
        public static LiveRates Shared { get; } = new LiveRates();

        public LiveRates(Func<long> now = null) { _now = now ?? (() => DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond); }

        public static bool IsRate(int ddi) => ddi == 2 || ddi == 7 || ddi == 12;
        /// <summary>L/ha, kg/ha or grains/m².</summary>
        public static string Unit(int ddi) => ddi == 2 ? "L/ha" : ddi == 7 ? "kg/ha" : "grains/m²";
        /// <summary>What one of the unit on one m² comes to: L, kg or grains.</summary>
        public static double PerSquareMetre(int ddi) => ddi == 12 ? 1 : 0.0001;
        private static double Steps(int ddi) => ddi == 2 ? 10000 : ddi == 7 ? 100 : 1000;

        /// <summary>A frame from the bus. True when it was a rate.</summary>
        public bool Heard(uint id, ReadOnlySpan<byte> data)
        {
            if (data.Length < 8 || ((id >> 16) & 0xFF) != 0xCB || (data[0] & 0x0F) != 3) return false;
            int ddi = data[2] | data[3] << 8;
            if (!IsRate(ddi)) return false;
            var e = new Entry { Address = (byte)id, Element = data[0] >> 4 | data[1] << 4, Ddi = ddi, Value = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(data.Slice(4)), At = _now() };
            lock (_lock)
            {
                _entries[(long)e.Address << 32 | (uint)e.Element << 16 | (uint)ddi] = e;
                if (!_said.TryGetValue(e.Address, out var said)) _said[e.Address] = said = new HashSet<(int, int)>();
                if (said.Add((e.Element, ddi))) _saidAt[e.Address] = e.At;
            }
            return true;
        }

        public void Clear() { lock (_lock) { _entries.Clear(); _said.Clear(); _saidAt.Clear(); } }

        /// <summary>The elements at an address that have said a rate, and its DDI, once all of them had the time to; else null.</summary>
        public List<(int Element, int Ddi)> Dosers(byte address)
        {
            lock (_lock) return _said.TryGetValue(address, out var said) && _now() - _saidAt[address] >= SettleMs ? said.OrderBy(s => s).ToList() : null;
        }

        /// <summary>The rate of the first of these elements that says one now.</summary>
        public Rate? Of(byte address, int ddi, IEnumerable<int> elements)
        {
            lock (_lock)
            {
                long now = _now();
                foreach (int n in elements)
                    if (_entries.TryGetValue((long)address << 32 | (uint)n << 16 | (uint)ddi, out var e) && now - e.At < FreshMs) return Make(e);
                return null;
            }
        }

        private static Rate Make(Entry e) => new Rate { Ddi = e.Ddi, Element = e.Element, Value = Math.Max(0, e.Value) / Steps(e.Ddi) };
    }
}
