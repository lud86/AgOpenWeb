// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

#nullable disable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.Isobus;
using AgOpenWeb.Services.RateMap;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.RateMap
{
    /// <summary>The map of what was applied: recording, file, totals, colours, export.</summary>
    [TestFixture]
    public class AppliedMapTests
    {
        private string _dir;
        [SetUp] public void Up() => _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "aog-applied-" + Guid.NewGuid().ToString("N"))).FullName;
        [TearDown] public void Down() => Directory.Delete(_dir, true);

        private static byte[] Said(int element, int ddi, int value) =>
            new[] { (byte)(element << 4 | 3), (byte)(element >> 4), (byte)ddi, (byte)(ddi >> 8) }.Concat(BitConverter.GetBytes(value)).ToArray();

        [Test]
        public void Rates_are_heard_and_forgotten()
        {
            long now = 10000;
            var r = new LiveRates(() => now);
            Assert.That(r.Heard(0x0CCB81A0, Said(21, 7, 19850)), Is.True);
            r.Heard(0x0CCB81A0, Said(2, 7, 20000));
            Assert.That(r.Heard(0x0CCB81A0, Said(2, 134, -21750)), Is.False);
            Assert.That(r.Of(0xA0, 7, new[] { 100, 21, 2 }).Value.Value, Is.EqualTo(198.5));
            Assert.That(r.Of(0xA0, 7, new[] { 500, 22, 2 }).Value.Value, Is.EqualTo(200));
            Assert.That(r.Of(0xA1, 7, new[] { 21 }), Is.Null);
            Assert.That(r.Dosers(0xA0), Is.Null, "others may follow");
            now += 3500;
            Assert.That(r.Dosers(0xA0), Is.EqualTo(new[] { (2, 7), (21, 7) }));
            Assert.That(r.Of(0xA0, 7, new[] { 21 }), Is.Null);
        }

        // Four sections of 2 m, two on each part, driven north.
        private static AppliedRecorder.Section[] At(double n, params bool[] open) =>
            Enumerable.Range(0, 4).Select(i => new AppliedRecorder.Section { IsOpen = open[i], Part = i / 2, LeftE = -4 + 2 * i, RightE = -2 + 2 * i, LeftN = n, RightN = n }).ToArray();

        private static Dictionary<int, AppliedRecorder.Dose> Doses(double left, double right) => new Dictionary<int, AppliedRecorder.Dose>
        { [0] = new AppliedRecorder.Dose { Name = "gauche", Ddi = 7, Rate = left }, [1] = new AppliedRecorder.Dose { Name = "droite", Ddi = 7, Rate = right, Target = 210 } };

        private List<AppliedStrip> Drive()
        {
            var made = new List<AppliedStrip>();
            var r = new AppliedRecorder(made.Add);
            // Closed for 10 m, open for 100 m (its first rate a second late), one section shut from 60 on, closed at 110.
            for (int i = 0; i <= 260; i++)
            {
                double n = i * 0.5;
                bool open = n > 10 && n <= 110;
                r.Step(i * 125, new DateTime(2026, 12, 28, 8, 0, 0, DateTimeKind.Utc).AddMilliseconds(i * 125), At(n, open && n <= 60, open, open, open), n < 14 ? Doses(0, 0) : Doses(200, 100), 14.4);
            }
            return made;
        }

        [Test]
        public void Area_and_quantity_are_those_of_the_ground_worked()
        {
            var made = Drive();
            double left = made.Where(s => s.Part == "gauche").Sum(s => s.Area), right = made.Where(s => s.Part == "droite").Sum(s => s.Area);
            Assert.That(right, Is.EqualTo(400).Within(3), "100 m of 4 m");
            Assert.That(left, Is.EqualTo(300).Within(3), "50 m of 4 m, 50 m of 2 m");
            Assert.That(made.All(s => s.Rate > 0), Is.True, "the rate it said late counts from the opening");
            Assert.That(made.Sum(s => s.Quantity), Is.EqualTo(300 * 0.02 + 400 * 0.01).Within(0.1));
            Assert.That(made.Count, Is.LessThan(90));
        }

        [Test]
        public void An_empty_hopper_shows()
        {
            var made = new List<AppliedStrip>();
            var r = new AppliedRecorder(made.Add);
            for (int i = 0; i < 200; i++) r.Step(i * 125, DateTime.UtcNow, At(i * 0.5, true, true, true, true), i < 100 ? Doses(200, 200) : Doses(0, 0), 14.4);
            Assert.That(made.Count(s => s.Rate == 0), Is.GreaterThan(10));
        }

        [Test]
        public void It_survives_a_restart_and_a_line_cut_short()
        {
            string path = AppliedMap.PathFor(_dir, "AMAZONE ZA-TS");
            var map = new AppliedMap(path);
            foreach (var s in Drive()) map.Add(s);
            map.Save();
            File.AppendAllText(path, "2026-12-28T08:10:00.0\\tEngrais\\tgauche\\t7\\t200".Replace("\\t", "\t"));
            var back = AppliedMap.Read(AppliedMap.Latest(_dir));
            Assert.That(back.Strips.Count, Is.EqualTo(map.Strips.Count));
            Assert.That(back.Totals()[0].Quantity, Is.EqualTo(map.Totals()[0].Quantity).Within(0.05));
            Assert.That(back.Strips.First(s => s.Part == "droite").Target, Is.EqualTo(210));
            Assert.That(back.Totals()[0].Mean, Is.EqualTo(10 / 0.07).Within(1.5));

            string kept = back.PutAway();
            Assert.That(Path.GetFileName(kept), Does.StartWith("2026-12-28_").And.EndsWith("_AMAZONE ZA-TS.txt"));
            Assert.That(AppliedMap.Latest(_dir), Is.Null);
        }

        [Test]
        public void The_shapefile_reads_back()
        {
            var map = new AppliedMap(AppliedMap.PathFor(_dir, "a"));
            foreach (var s in Drive()) map.Add(s);
            string path = Path.Combine(_dir, "sortie");
            map.WriteShapefile(path, (e, n) => (0.9 + e / 77000, 46.2 + n / 111000));
            var read = RateMapReader.Read(new[] { ".shp", ".dbf", ".prj" }.Select(x => ("sortie" + x, File.ReadAllBytes(path + x))).ToArray());
            Assert.That(read.Zones.Count, Is.EqualTo(map.Strips.Count));
            int dose = read.Columns.ToList().IndexOf("DOSE");
            Assert.That(read.Zones.Select(z => z.Values[dose].Value).Distinct().OrderBy(v => v), Is.EqualTo(new[] { 100.0, 200.0 }));
        }

        private static string Products(ImplementPool pool, params (int, int)[] said) => string.Join(" | ", AppliedProduct.Of(pool, said).Select(p => p.Name + ":" + string.Join(",", p.Dosers)));

        [Test]
        public void Dosers_side_by_side_are_one_product_and_over_each_other_several()
        {
            // As the ZA-TS: the whole, its left and its right, two sections each.
            var p = new Isobus.IsobusToolTests.Pool(1, "ZA-TS");
            int root = p.Element(1, "Epandeur", 0), all = p.Element(2, "Zones d'épandage", root), left = p.Element(2, "Zones d'épandage gauche", all), right = p.Element(2, "Zones d'épandage droite", all);
            foreach (int half in new[] { left, left, right, right }) p.Element(4, "s", half);
            var pool = ImplementPool.Parse(p.Bytes);
            Assert.That(Products(pool, (1, 7), (2, 7), (3, 7)), Is.EqualTo("Zones d'épandage:1,2,3"));
            Assert.That(AppliedProduct.Of(pool, new[] { (1, 7), (2, 7), (3, 7) })[0].BySection.Select(b => string.Join(",", b)), Is.EqualTo(new[] { "2,1", "2,1", "3,1", "3,1" }));
            Assert.That(Products(pool, (2, 7), (3, 7)), Is.EqualTo("Zones d'épandage:2,3"));

            // As Ludovic's seeder: two metering drums on one boom of six rows, then a fertiliser hopper; the boom says their sum.
            p = new Isobus.IsobusToolTests.Pool(2, "Semoir");
            root = p.Element(1, "Semoir", 0); int boom = p.Element(2, "Rampe semis", root);
            for (int i = 0; i < 6; i++) p.Element(4, "Rang", boom);
            p.Element(3, "Graines 1", boom); p.Element(3, "Graines 2", boom); p.Element(3, "Engrais", root); // 8, 9, 10
            pool = ImplementPool.Parse(p.Bytes);
            Assert.That(Products(pool, (1, 12), (8, 12), (9, 12), (10, 7)), Is.EqualTo("Graines 1:8 | Graines 2:9 | Engrais:10"));
            Assert.That(AppliedProduct.Of(pool, new[] { (10, 7) })[0].BySection.Length, Is.EqualTo(6));
            // The same drum in grains and in kilos.
            Assert.That(Products(pool, (8, 12), (8, 7)), Is.EqualTo("Graines 1 (kg/ha):8 | Graines 1 (grains/m²):8"));
            // Each row by itself is still one product.
            Assert.That(Products(pool, Enumerable.Range(2, 6).Select(i => (i, 12)).ToArray()), Is.EqualTo("Rang:2,3,4,5,6,7"));
        }

        [Test]
        public void Products_keep_their_own_totals_and_file()
        {
            var map = new AppliedMap(AppliedMap.PathFor(_dir, "a"));
            foreach (string product in new[] { "Graines 1", "Engrais" }) foreach (var s in Drive()) { s.Product = product; if (product == "Engrais") s.Rate /= 2; map.Add(s); }
            map.Save();
            var t = AppliedMap.Read(map.FilePath).Totals();
            Assert.That(t.Select(x => x.Product), Is.EqualTo(new[] { "Graines 1", "Engrais" }));
            Assert.That(t[1].Quantity, Is.EqualTo(t[0].Quantity / 2).Within(0.05));
            map.WriteShapefile(Path.Combine(_dir, "engrais"), (e, n) => (0.9 + e / 77000, 46.2 + n / 111000), "Engrais");
            var read = RateMapReader.Read(new[] { ".shp", ".dbf", ".prj" }.Select(x => ("engrais" + x, File.ReadAllBytes(Path.Combine(_dir, "engrais" + x)))).ToArray());
            Assert.That(read.Zones.Count, Is.EqualTo(map.Strips.Count / 2));
        }

        [Test]
        public void The_scale_is_round_and_leaves_noise_alone()
        {
            var even = AppliedMap.ScaleOf(Enumerable.Range(0, 100).Select(i => 198 + i % 5 * 1.0));
            Assert.That(even.Step, Is.GreaterThanOrEqualTo(10));
            Assert.That(new[] { even.Low, even.Count }, Is.EqualTo(new[] { 200.0, 1 }));
            var wide = AppliedMap.ScaleOf(new[] { 100.0, 150, 200, 250, 300 }.SelectMany(v => Enumerable.Repeat(v, 20)));
            Assert.That(wide.Count, Is.InRange(4, 7));
            Assert.That(AppliedMap.StepOf(wide, 0), Is.EqualTo(-1));
            Assert.That(AppliedMap.StepOf(wide, 100), Is.EqualTo(0));
            Assert.That(AppliedMap.StepOf(wide, 9000), Is.EqualTo(wide.Count - 1));
        }

        // The whole of it: a spreader with a side each, in a job's folder that gets its name while it works.
        [Test]
        public void The_service_records_saves_and_goes_on_after_a_restart()
        {
            var p = new Isobus.IsobusToolTests.Pool(1, "ZA-TS");
            int root = p.Element(1, "Epandeur", 0), all = p.Element(2, "Zones", root), left = p.Element(2, "Zones gauche", all), right = p.Element(2, "Zones droite", all);
            foreach (int half in new[] { left, left, right, right }) p.Element(4, "s", half);
            var pool = ImplementPool.Parse(p.Bytes);
            long now = 100000;
            var rates = new LiveRates(() => now);
            string job = Directory.CreateDirectory(Path.Combine(_dir, "unsaved")).FullName, folder = job;
            var asked = new List<(int, int, double)>();
            AppliedMapService Make() => new AppliedMapService(() => (folder, folder == null ? null : _dir, new Wgs84(46.2, 0.9)), () => (pool, 0xA0, "ZA-TS"), () => asked, _dir, rates, () => now);
            void Go(AppliedMapService s, double from, double to, int l, int r)
            {
                for (double n = from; n < to; n += 0.5)
                {
                    now += 125;
                    rates.Heard(0x0CCB81A0, Said(1, 7, (l + r) * 50)); rates.Heard(0x0CCB81A0, Said(2, 7, l * 100)); rates.Heard(0x0CCB81A0, Said(3, 7, r * 100));
                    s.Step(Enumerable.Range(0, 4).Select(i => new AppliedMapService.Place(true, new Vec2(-4 + 2 * i, n), new Vec2(-2 + 2 * i, n))).ToArray(), 14.4);
                    if (now % 1000 == 0) s.Tick();
                }
            }
            var service = Make();
            Go(service, 0, 100, 200, 100);
            Assert.That(service.StateJson(), Does.Contain("\"unit\":\"kg/ha\"").And.Contain("\"tool\":\"ZA-TS\""));
            // The job is given its name.
            string named = Path.Combine(_dir, "Engrais");
            Directory.Move(job, named); folder = named;
            asked.Add((1, 6, 21000));
            Go(service, 100, 200, 200, 100);
            Assert.That(service.StateJson(), Does.Contain("\"mean\":150"));
            service.Dispose();
            Assert.That(Directory.Exists(job), Is.False);
            string file = AppliedMap.Latest(named);
            var kept = AppliedMap.Read(file);
            Assert.That(kept.Strips.Sum(s => s.Area), Is.EqualTo(1520).Within(40), "8 m wide, from the moment all rates had been said: 2.5 s");
            Assert.That(kept.Strips.Last().Target, Is.EqualTo(210));
            Assert.That(File.Exists(Path.ChangeExtension(file, ".shp")), Is.True);

            service = Make();
            service.Tick();
            using (var json = System.Text.Json.JsonDocument.Parse(service.StateJson()))
            {
                var o = json.RootElement;
                Assert.That(o.GetProperty("count").GetInt32(), Is.EqualTo(kept.Strips.Count));
                byte[] sent = service.Strips(o.GetProperty("version").GetInt32(), 0);
                Assert.That(sent.Length, Is.EqualTo(8 + kept.Strips.Sum(s => 8 + 4 * s.Corners.Length)));
                Assert.That(service.Strips(o.GetProperty("version").GetInt32() + 1, 0), Is.Empty);
            }
            service.PutAway();
            Assert.That(service.StateJson(), Does.Contain("\"count\":0"));
            Assert.That(Directory.GetFiles(Path.Combine(named, "applied")).Select(Path.GetExtension), Is.EquivalentTo(new[] { ".txt", ".shp", ".shx", ".dbf", ".prj", ".cpg" }));
        }

        // Worked without a job: saved to one it goes along; not saved, it stays in the field under its date.
        [TestCase(true)]
        [TestCase(false)]
        public void Work_without_a_job_is_kept(bool isSaved)
        {
            var p = new Isobus.IsobusToolTests.Pool(1, "ZA-TS");
            int root = p.Element(1, "Epandeur", 0), all = p.Element(2, "Zones", root);
            p.Element(4, "s", all); p.Element(4, "s", all);
            var pool = ImplementPool.Parse(p.Bytes);
            long now = 100000;
            var rates = new LiveRates(() => now);
            string field = Directory.CreateDirectory(Path.Combine(_dir, "champ")).FullName, folder = field, own = field;
            var service = new AppliedMapService(() => (folder, own, new Wgs84(46.2, 0.9)), () => (pool, 0xA0, "ZA-TS"), () => new List<(int, int, double)>(), _dir, rates, () => now);
            for (double n = 0; n < 60; n += 0.5)
            {
                now += 125;
                rates.Heard(0x0CCB81A0, Said(1, 7, 20000));
                service.Step(Enumerable.Range(0, 2).Select(i => new AppliedMapService.Place(true, new Vec2(4 * i, n), new Vec2(4 + 4 * i, n))).ToArray(), 14.4);
            }
            string job = Path.Combine(field, "jobs", "Azote");
            if (isSaved) { Directory.CreateDirectory(job); folder = job; service.Changed(); }
            folder = own = null; service.Changed();
            string at = Path.Combine(isSaved ? job : field, "applied");
            Assert.That(Directory.GetFiles(at, "*.txt").Select(Path.GetFileName), Has.One.Items.And.All.Matches<string>(f => f.StartsWith(AppliedMap.Current) == isSaved));
            Assert.That(AppliedMap.Read(Directory.GetFiles(at, "*.txt")[0]).Strips.Sum(s => s.Area), Is.GreaterThan(300));
            Assert.That(Directory.GetFiles(at, "*.shp"), Has.Length.EqualTo(1));
            Assert.That(AppliedMap.Latest(field), Is.Null);
            service.Dispose();
        }
    }
}
