// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

#nullable disable // shared with the AgOpenGPS version of this fork

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using AgOpenWeb.Services.Isobus;

namespace AgOpenWeb.Services.RateMap
{
    /// <summary>A stretch of ground worked at one rate by the sections of one part of the implement.</summary>
    public sealed class AppliedStrip
    {
        /// <summary>UTC.</summary>
        public DateTime Time;
        /// <summary>What was applied, for an implement with several products; and the part of the implement that did.</summary>
        public string Product = "", Part = "";
        public int Ddi;
        /// <summary>L/ha, kg/ha or grains/m²: what the implement says it applied, and what was asked (null: not by a map).</summary>
        public double Rate;
        public double? Target;
        /// <summary>km/h</summary>
        public double Speed;
        /// <summary>Field metres, four corners for each section: start left, start right, end right, end left (east, north).</summary>
        public float[] Corners;

        public int Sections => Corners.Length / 8;
        public double Area
        {
            get { double a = 0; for (int i = 0; i + 8 <= Corners.Length; i += 8) a += Math.Abs(Signed(Corners, i)); return a; }
        }
        /// <summary>L, kg or grains.</summary>
        public double Quantity => Area * Rate * LiveRates.PerSquareMetre(Ddi);

        internal static double Signed(float[] c, int at)
        {
            double a = 0;
            for (int k = 0; k < 4; k++)
            {
                int p = at + 2 * k, q = at + 2 * ((k + 1) % 4);
                a += (double)(c[p] - c[at]) * (c[q + 1] - c[at + 1]) - (double)(c[q] - c[at]) * (c[p + 1] - c[at + 1]);
            }
            return a / 2;
        }
    }

    /// <summary>
    /// What was applied on a field with one implement, as it was recorded: a text file of one line a strip, added to as the
    /// work goes on, so that a power cut costs a few seconds. It goes on until the operator clears the worked area; then it
    /// is put away under its date. For other programs it is written as a shapefile.
    /// </summary>
    public sealed class AppliedMap
    {
        public const string Folder = "applied", Current = "en-cours_";
        private static readonly CultureInfo C = CultureInfo.InvariantCulture;
        private readonly List<string> _unsaved = new List<string>();

        public AppliedMap(string path) { FilePath = path; }

        public string FilePath { get; private set; }
        /// <summary>Its folder got another name: what isn't written yet goes there.</summary>
        public void MovedTo(string path) => FilePath = path;
        public List<AppliedStrip> Strips { get; } = new List<AppliedStrip>();

        public static string PathFor(string fieldDir, string tool)
        {
            string name = string.Concat(tool.Select(c => char.IsControl(c) || "/\\:*?\"<>|".IndexOf(c) >= 0 ? '-' : c)).Trim(' ', '.');
            return Path.Combine(fieldDir, Folder, Current + (name == "" ? "outil" : name) + ".txt");
        }

        /// <summary>The file with this implement's work, or the one written last when none is connected.</summary>
        public static string Latest(string fieldDir)
        {
            string dir = Path.Combine(fieldDir, Folder);
            return !Directory.Exists(dir) ? null : new DirectoryInfo(dir).GetFiles(Current + "*.txt").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()?.FullName;
        }

        public void Add(AppliedStrip s)
        {
            Strips.Add(s);
            var b = new StringBuilder(64 + s.Corners.Length * 8);
            b.Append(s.Time.ToString("yyyy-MM-ddTHH:mm:ss.f", C)).Append('\t').Append(s.Product.Replace('\t', ' ')).Append('\t').Append(s.Part.Replace('\t', ' ')).Append('\t').Append(s.Ddi).Append('\t')
                .Append(s.Rate.ToString("0.###", C)).Append('\t').Append(s.Target?.ToString("0.###", C)).Append('\t').Append(s.Speed.ToString("0.0", C)).Append('\t');
            for (int i = 0; i < s.Corners.Length; i++) { if (i > 0) b.Append(' '); b.Append(s.Corners[i].ToString("0.##", C)); }
            _unsaved.Add(b.ToString());
        }

        /// <exception cref="IOException">Kept for the next time.</exception>
        public void Save()
        {
            if (_unsaved.Count == 0) return;
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            File.AppendAllLines(FilePath, _unsaved);
            _unsaved.Clear();
        }

        /// <summary>A line cut short by a power cut is left out.</summary>
        public static AppliedMap Read(string path)
        {
            var map = new AppliedMap(path);
            if (!File.Exists(path)) return map;
            foreach (string line in File.ReadLines(path))
            {
                var p = line.Split('\t');
                if (p.Length != 8 || !DateTime.TryParse(p[0], C, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time)
                    || !int.TryParse(p[3], NumberStyles.Integer, C, out int ddi) || !double.TryParse(p[4], NumberStyles.Float, C, out double rate)
                    || !double.TryParse(p[6], NumberStyles.Float, C, out double speed)) continue;
                var words = p[7].Split(' ');
                var corners = new float[words.Length];
                bool ok = words.Length >= 8 && words.Length % 8 == 0;
                for (int i = 0; ok && i < words.Length; i++) ok = float.TryParse(words[i], NumberStyles.Float, C, out corners[i]);
                if (!ok) continue;
                map.Strips.Add(new AppliedStrip { Time = time, Product = p[1], Part = p[2], Ddi = ddi, Rate = rate, Speed = speed, Corners = corners,
                    Target = double.TryParse(p[5], NumberStyles.Float, C, out double t) ? t : (double?)null });
            }
            return map;
        }

        /// <summary>The work is over: its file gets the date of its beginning, and the next strip begins another.</summary>
        public string PutAway()
        {
            Save();
            if (!File.Exists(FilePath)) return null;
            string name = Path.GetFileName(FilePath).Substring(Current.Length);
            string start = (Strips.Count > 0 ? Strips[0].Time : File.GetCreationTimeUtc(FilePath)).ToLocalTime().ToString("yyyy-MM-dd_HHmm", C);
            string to = Path.Combine(Path.GetDirectoryName(FilePath), start + "_" + name);
            for (int i = 2; File.Exists(to); i++) to = Path.Combine(Path.GetDirectoryName(FilePath), start + "-" + i + "_" + name);
            File.Move(FilePath, to);
            return to;
        }

        public sealed class Total { public string Product; public int Ddi; public double Area, Quantity, Mean; }

        /// <summary>ha, L or kg or grains, and the mean rate; one for each product. Ground worked twice counts twice.</summary>
        public List<Total> Totals() => Strips.GroupBy(s => (s.Product, s.Ddi)).Select(g =>
        {
            double area = g.Sum(s => s.Area), quantity = g.Sum(s => s.Quantity);
            return new Total { Product = g.Key.Product, Ddi = g.Key.Ddi, Area = area / 10000, Quantity = quantity, Mean = area > 0 ? quantity / area / LiveRates.PerSquareMetre(g.Key.Ddi) : 0 };
        }).ToList();

        // ---- Colours ----

        /// <summary>The steps of the scale: the middle of the first one, and how far apart they are.</summary>
        public struct Scale { public double Low, Step; public int Count; }

        /// <summary>At most seven steps of a round width around the rates that were applied, the odd ones left out. Not finer
        /// than a twentieth of the rate: a spreader's rate always moves a little, and that isn't a difference in the field.</summary>
        public static Scale ScaleOf(IEnumerable<double> rates)
        {
            var v = rates.Where(r => r > 0).OrderBy(r => r).ToArray();
            if (v.Length == 0) return new Scale { Low = 0, Step = 1, Count = 1 };
            double low = v[(int)(v.Length * 0.02)], high = v[(int)((v.Length - 1) * 0.98)], middle = v[v.Length / 2];
            double step = Round(Math.Max((high - low) / 6, middle / 20));
            while (true)
            {
                double first = Math.Max(1, Math.Round(low / step)) * step;
                int count = Math.Max(1, (int)Math.Round((high - first) / step) + 1);
                if (count <= 7) return new Scale { Low = first, Step = step, Count = count };
                step = Round(step * 1.01);
            }
        }

        // The next of 1, 2, 5, 10...
        private static double Round(double x)
        {
            double p = Math.Pow(10, Math.Floor(Math.Log10(x)));
            foreach (double m in new[] { 1.0, 2.0, 5.0 }) if (x <= m * p * (1 + 1e-9)) return m * p;
            return 10 * p;
        }

        /// <summary>The step a rate is in; -1: nothing came out.</summary>
        public static int StepOf(Scale s, double rate) => rate <= 0 ? -1 : Math.Max(0, Math.Min(s.Count - 1, (int)Math.Round((rate - s.Low) / s.Step)));

        // ---- Shapefile ----

        /// <summary>product: only its strips; null: all. path: without its extension. toWgs84: field metres (east, north) to degrees (longitude, latitude).</summary>
        public void WriteShapefile(string path, Func<double, double, (double Lon, double Lat)> toWgs84, string product = null)
        {
            var Strips = this.Strips.Where(s => product == null || s.Product == product).ToList();
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (var shp = new MemoryStream())
            using (var shx = new MemoryStream())
            using (var dbf = new MemoryStream())
            {
                var shape = new BinaryWriter(shp); var index = new BinaryWriter(shx); var table = new BinaryWriter(dbf);
                shape.Write(new byte[100]); index.Write(new byte[100]);
                var fields = new[] { ("HEURE", 'C', 19, 0), ("PRODUIT", 'C', 40, 0), ("PARTIE", 'C', 30, 0), ("DOSE", 'N', 12, 2), ("DEMANDE", 'N', 12, 2), ("UNITE", 'C', 10, 0), ("VITESSE", 'N', 6, 1), ("TRONCONS", 'N', 3, 0), ("SURF_M2", 'N', 12, 1), ("QUANTITE", 'N', 14, 3) };
                table.Write((byte)3); table.Write((byte)(DateTime.Now.Year - 1900)); table.Write((byte)DateTime.Now.Month); table.Write((byte)DateTime.Now.Day);
                table.Write(Strips.Count); table.Write((ushort)(33 + 32 * fields.Length)); table.Write((ushort)(1 + fields.Sum(f => f.Item3))); table.Write(new byte[20]);
                foreach (var f in fields)
                {
                    table.Write(Encoding.ASCII.GetBytes(f.Item1.PadRight(11, '\0'))); table.Write((byte)f.Item2); table.Write(new byte[4]);
                    table.Write((byte)f.Item3); table.Write((byte)f.Item4); table.Write(new byte[14]);
                }
                table.Write((byte)0x0D);

                double[] all = { double.MaxValue, double.MaxValue, double.MinValue, double.MinValue };
                int number = 0;
                foreach (var s in Strips)
                {
                    var points = new List<(double X, double Y)>();
                    for (int i = 0; i + 8 <= s.Corners.Length; i += 8)
                    {
                        // Outer rings go clockwise.
                        bool turned = AppliedStrip.Signed(s.Corners, i) > 0;
                        for (int k = 0; k <= 4; k++)
                        {
                            int c = i + 2 * (turned ? (4 - k) % 4 : k % 4);
                            var w = toWgs84(s.Corners[c], s.Corners[c + 1]);
                            points.Add((w.Lon, w.Lat));
                        }
                    }
                    int parts = points.Count / 5, words = (4 + 32 + 8 + 4 * parts + 16 * points.Count) / 2;
                    Big(index, (int)(shp.Position / 2)); Big(index, words);
                    Big(shape, ++number); Big(shape, words);
                    double x0 = points.Min(p => p.X), y0 = points.Min(p => p.Y), x1 = points.Max(p => p.X), y1 = points.Max(p => p.Y);
                    all[0] = Math.Min(all[0], x0); all[1] = Math.Min(all[1], y0); all[2] = Math.Max(all[2], x1); all[3] = Math.Max(all[3], y1);
                    shape.Write(5); foreach (double v in new[] { x0, y0, x1, y1 }) shape.Write(v);
                    shape.Write(parts); shape.Write(points.Count);
                    for (int k = 0; k < parts; k++) shape.Write(5 * k);
                    foreach (var p in points) { shape.Write(p.X); shape.Write(p.Y); }

                    var row = new object[] { s.Time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", C), s.Product, s.Part, s.Rate, s.Target, LiveRates.Unit(s.Ddi), s.Speed, (double)s.Sections, s.Area, s.Quantity };
                    table.Write((byte)' ');
                    for (int k = 0; k < fields.Length; k++)
                    {
                        var (_, type, length, decimals) = fields[k];
                        string text = row[k] == null ? "" : row[k] is double v ? v.ToString("F" + decimals, C) : (string)row[k];
                        var bytes = Encoding.UTF8.GetBytes(text);
                        if (bytes.Length > length) bytes = Encoding.UTF8.GetBytes(text.Substring(0, length / 2));
                        var cell = Enumerable.Repeat((byte)' ', length).ToArray();
                        bytes.CopyTo(cell, type == 'N' ? length - bytes.Length : 0);
                        table.Write(cell);
                    }
                }
                table.Write((byte)0x1A);
                if (Strips.Count == 0) all = new double[4];
                foreach (var stream in new[] { shp, shx })
                {
                    int length = (int)stream.Length / 2;
                    stream.Position = 0;
                    var w = new BinaryWriter(stream);
                    Big(w, 9994); w.Write(new byte[20]); Big(w, length); w.Write(1000); w.Write(5);
                    foreach (double v in all) w.Write(v);
                }
                File.WriteAllBytes(path + ".shp", shp.ToArray()); File.WriteAllBytes(path + ".shx", shx.ToArray()); File.WriteAllBytes(path + ".dbf", dbf.ToArray());
                File.WriteAllText(path + ".cpg", "UTF-8");
                File.WriteAllText(path + ".prj", "GEOGCS[\"GCS_WGS_1984\",DATUM[\"D_WGS_1984\",SPHEROID[\"WGS_1984\",6378137.0,298.257223563]],PRIMEM[\"Greenwich\",0.0],UNIT[\"Degree\",0.0174532925199433]]");
            }
        }

        private static void Big(BinaryWriter w, int v) { var b = BitConverter.GetBytes(v); Array.Reverse(b); w.Write(b); }
    }

    /// <summary>Makes the strips from where the sections are and what the implement says it applies.</summary>
    public sealed class AppliedRecorder
    {
        public struct Section
        {
            public bool IsOpen;
            public double LeftE, LeftN, RightE, RightN;
            /// <summary>The part of the implement that doses it.</summary>
            public int Part;
        }

        public struct Dose { public string Name; public int Ddi; public double Rate; public double? Target; }

        /// <summary>m between two strips while nothing changes.</summary>
        public const double Length = 3;
        // An implement says its rate once a second: the zero it said last holds while its sections open.
        private const int StartMs = 2500;

        private sealed class Part
        {
            public Section[] From; public Dose Dose; public long Opened;
            public readonly List<AppliedStrip> Waiting = new List<AppliedStrip>();
        }

        private readonly Dictionary<int, Part> _parts = new Dictionary<int, Part>();
        private readonly Action<AppliedStrip> _made;
        private Section[] _last;

        public AppliedRecorder(Action<AppliedStrip> made) { _made = made; }

        /// <summary>The next position doesn't follow on this one.</summary>
        public void Break() { foreach (var p in _parts.Values) Flush(p); _parts.Clear(); _last = null; }

        /// <summary>For each position. doses: by part; a part without one isn't recorded.</summary>
        public void Step(long now, DateTime time, Section[] at, IReadOnlyDictionary<int, Dose> doses, double speed)
        {
            if (_last != null && (_last.Length != at.Length || Far(_last[0], at[0]))) Break();
            var last = _last ?? at;
            foreach (int id in at.Select(s => s.Part).Concat(_parts.Keys).Distinct().ToList())
            {
                _parts.TryGetValue(id, out var p);
                bool known = doses.TryGetValue(id, out var dose), open = known && at.Any(s => s.IsOpen && s.Part == id);
                if (p != null)
                {
                    bool same = open && Enumerable.Range(0, at.Length).All(i => (at[i].IsOpen && at[i].Part == id) == (p.From[i].IsOpen && p.From[i].Part == id));
                    if (same && dose.Ddi == p.Dose.Ddi && dose.Target == p.Dose.Target && Math.Abs(dose.Rate - p.Dose.Rate) <= 0.02 * p.Dose.Rate && Moved(p.From, at, id) < Length) continue;
                    // What is said now is what was applied until now.
                    Make(p, id, at, known && dose.Ddi == p.Dose.Ddi && open ? dose : p.Dose, time, speed, now);
                    if (!open) { Flush(p); _parts.Remove(id); continue; }
                    p.Dose = dose;
                    p.From = Start(at, p.From, last);
                    continue;
                }
                if (!open) continue;
                _parts[id] = new Part { From = Start(at, null, last), Dose = dose, Opened = now };
            }
            _last = (Section[])at.Clone();
        }

        // A section that has just opened begins where it was a moment ago: a spreader's jumps ahead when it opens.
        private static Section[] Start(Section[] at, Section[] before, Section[] last)
        {
            var from = (Section[])at.Clone();
            for (int i = 0; i < from.Length; i++)
            {
                if (!at[i].IsOpen || last[i].IsOpen || before != null && before[i].IsOpen) continue;
                from[i] = last[i]; from[i].IsOpen = true; from[i].Part = at[i].Part;
            }
            return from;
        }

        private void Make(Part p, int id, Section[] to, Dose dose, DateTime time, double speed, long now)
        {
            var c = new List<float>();
            for (int i = 0; i < to.Length; i++)
            {
                var a = p.From[i]; var b = to[i];
                if (!a.IsOpen || a.Part != id) continue;
                foreach (double v in new[] { a.LeftE, a.LeftN, a.RightE, a.RightN, b.RightE, b.RightN, b.LeftE, b.LeftN }) c.Add((float)v);
            }
            var s = new AppliedStrip { Time = time, Part = dose.Name ?? "", Ddi = dose.Ddi, Rate = dose.Rate, Target = dose.Target, Speed = speed, Corners = c.ToArray() };
            if (s.Corners.Length == 0 || s.Area < 0.01) return;
            if (s.Rate <= 0 && now - p.Opened < StartMs) { p.Waiting.Add(s); return; }
            if (s.Rate > 0 && now - p.Opened < 2 * StartMs) foreach (var w in p.Waiting) w.Rate = s.Rate;
            Flush(p);
            _made(s);
        }

        private void Flush(Part p) { foreach (var w in p.Waiting) _made(w); p.Waiting.Clear(); }

        private static bool Far(Section a, Section b) => Math.Abs(a.LeftE - b.LeftE) > 60 || Math.Abs(a.LeftN - b.LeftN) > 60;

        private static double Moved(Section[] a, Section[] b, int id)
        {
            double most = 0;
            for (int i = 0; i < a.Length; i++)
            {
                if (!a[i].IsOpen || a[i].Part != id) continue;
                most = Math.Max(most, Math.Max(Distance(a[i].LeftE - b[i].LeftE, a[i].LeftN - b[i].LeftN), Distance(a[i].RightE - b[i].RightE, a[i].RightN - b[i].RightN)));
            }
            return most;
        }

        private static double Distance(double x, double y) => Math.Sqrt(x * x + y * y);
    }
}
