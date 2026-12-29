// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

#nullable disable // shared with the AgOpenGPS version of this fork

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Services.Isobus;

namespace AgOpenWeb.Services.RateMap
{
    /// <summary>
    /// One of the things an implement applies on the same ground: seed, fertiliser, granules... An implement says a rate for
    /// each of its dosers. Those side by side (a spreader's left and right) make one product; those that work the same
    /// sections are products over each other, each with its own map.
    /// </summary>
    public sealed class AppliedProduct
    {
        public string Name;
        /// <summary>Of the rate applied: 2, 7 or 12.</summary>
        public int Ddi;
        /// <summary>Element numbers of its dosers.</summary>
        public IReadOnlyList<int> Dosers;
        /// <summary>For each section, the dosers it can take its rate from, the nearest first.</summary>
        public IReadOnlyList<int>[] BySection;

        /// <param name="said">The elements that say a rate, and its DDI.</param>
        public static List<AppliedProduct> Of(ImplementPool pool, IEnumerable<(int Element, int Ddi)> said)
        {
            var products = new List<AppliedProduct>();
            int sections = Math.Max(1, pool.SectionCount);
            foreach (var kind in said.Distinct().Where(s => pool.Knows(s.Element)).GroupBy(s => s.Ddi).OrderBy(g => g.Key))
            {
                List<int> all = kind.Select(s => s.Element).OrderBy(pool.OrderOf).ToList();
                bool Related(int a, int b) => pool.IsWithin(a, b) || pool.IsWithin(b, a);
                bool Over(int a, int b) => !Related(a, b) && pool.Covers(a).Intersect(pool.Covers(b)).Any();
                // The sum of several products over each other is none of them.
                var dosers = all.Where(a => pool.Covers(a).Count > 0 && !all.Any(b => all.Any(c => b != c && b != a && c != a && pool.IsWithin(b, a) && pool.IsWithin(c, a) && Over(b, c)))).ToList();
                var layers = new List<List<int>>();
                foreach (int e in dosers)
                {
                    var layer = layers.FirstOrDefault(l => l.Any(m => Related(m, e)) && !l.Any(m => Over(m, e))) ?? layers.FirstOrDefault(l => !l.Any(m => Over(m, e)));
                    if (layer == null) layers.Add(layer = new List<int>());
                    layer.Add(e);
                }
                foreach (var l in layers)
                    products.Add(new AppliedProduct
                    {
                        Ddi = kind.Key, Dosers = l, Name = NameOf(pool, l),
                        BySection = Enumerable.Range(0, sections).Select(i => (IReadOnlyList<int>)l.Where(e => pool.Covers(e).Contains(i)).OrderByDescending(pool.DepthOf).ToList()).ToArray(),
                    });
            }
            products = products.OrderBy(p => pool.OrderOf(p.Dosers[0])).ThenBy(p => p.Ddi).ToList();
            foreach (var same in products.GroupBy(p => p.Name).Where(g => g.Count() > 1).ToList())
                foreach (var p in same) p.Name += " (" + LiveRates.Unit(p.Ddi) + ")";
            foreach (var same in products.GroupBy(p => p.Name).Where(g => g.Count() > 1).ToList())
            {
                int n = 0;
                foreach (var p in same) p.Name += " " + ++n;
            }
            return products;
        }

        private static string NameOf(ImplementPool pool, List<int> dosers)
        {
            string name;
            int whole = dosers.FindIndex(e => dosers.All(o => o == e || pool.IsWithin(o, e)));
            if (whole >= 0) name = pool.NameOf(dosers[whole]);
            else
            {
                // "Engrais gauche", "Engrais droite"
                var words = dosers.Select(e => pool.NameOf(e).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)).ToList();
                int shared = 0;
                while (words.All(w => w.Length > shared && string.Equals(w[shared], words[0][shared], StringComparison.OrdinalIgnoreCase))) shared++;
                name = shared > 0 ? string.Join(" ", words[0].Take(shared)) : pool.NameOf(dosers[0]);
            }
            name = name.Replace('\t', ' ').Trim('\0', ' ');
            return name == "" ? "Doseur" : name;
        }
    }
}
