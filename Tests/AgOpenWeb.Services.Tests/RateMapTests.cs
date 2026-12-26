// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using AgOpenWeb.Models;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.RateMap;
using NSubstitute;

namespace AgOpenWeb.Services.Tests;

/// <summary>Variable rate from a map (lud86 fork): the files, the place, the dose and what goes to the task controller.</summary>
[TestFixture]
public class RateMapTests
{
    private const string Geo93 = "GEOGCS[\"GCS_RGF_1993\",DATUM[\"D_RGF_1993\",SPHEROID[\"GRS_1980\",6378137.0,298.257222101]],PRIMEM[\"Greenwich\",0.0],UNIT[\"Degree\",0.0174532925199433]]";
    private const string Geo84 = "GEOGCS[\"GCS_WGS_1984\",DATUM[\"D_WGS_1984\",SPHEROID[\"WGS_1984\",6378137.0,298.257223563]],PRIMEM[\"Greenwich\",0.0],UNIT[\"Degree\",0.0174532925199433]]";
    private static string Prj(string geo, string projection, string parameters)
        => $"PROJCS[\"x\",{geo},PROJECTION[\"{projection}\"],{string.Concat(parameters.Split(' ').Select(p => $"PARAMETER[\"{p.Split('=')[0]}\",{p.Split('=')[1]}],"))}UNIT[\"Meter\",1.0]]";
    private static readonly string L93 = Prj(Geo93, "Lambert_Conformal_Conic", "False_Easting=700000.0 False_Northing=6600000.0 Central_Meridian=3.0 Standard_Parallel_1=49.0 Standard_Parallel_2=44.0 Latitude_Of_Origin=46.5");

    // Expected values: PROJ (EPSG:2154, 3946, 32631, 3857).
    private static readonly object[] Points =
    {
        new object[] { L93, 540000, 6570000, 0.9244347432, 46.2109230858 },
        new object[] { Prj(Geo93, "Lambert_Conformal_Conic", "False_Easting=1700000.0 False_Northing=5200000.0 Central_Meridian=3.0 Standard_Parallel_1=45.25 Standard_Parallel_2=46.75 Latitude_Of_Origin=46.0"), 1400000, 5150000, -0.8390186996, 45.4850438227 },
        new object[] { Prj(Geo84, "Transverse_Mercator", "False_Easting=500000.0 False_Northing=0.0 Central_Meridian=3.0 Scale_Factor=0.9996 Latitude_Of_Origin=0.0"), 300000, 5130000, 0.4032688092, 46.2940798510 },
        new object[] { Prj(Geo84, "Mercator_Auxiliary_Sphere", "False_Easting=0.0 False_Northing=0.0 Central_Meridian=0.0 Standard_Parallel_1=0.0 Auxiliary_Sphere_Type=0.0"), 80000, 5810000, 0.7186522273, 46.1847181086 },
        new object[] { Geo84, 0.9, 46.2, 0.9, 46.2 },
    };

    [TestCaseSource(nameof(Points))]
    public void A_prj_gives_the_place_to_a_centimetre(string prj, double x, double y, double lon, double lat)
    {
        var p = MapProjection.FromPrj(prj).ToWgs84(x, y);
        Assert.That(p.Lon, Is.EqualTo(lon).Within(1e-7));
        Assert.That(p.Lat, Is.EqualTo(lat).Within(1e-7));
    }

    [TestCase("PROJCS[\"Lambert II\",GEOGCS[\"NTF\",DATUM[\"Nouvelle_Triangulation_Francaise\",SPHEROID[\"Clarke 1880\",6378249.2,293.4660212936269],TOWGS84[-168,-60,320,0,0,0,0]],UNIT[\"degree\",0.0174532925199433]],PROJECTION[\"Lambert_Conformal_Conic_1SP\"],UNIT[\"metre\",1]]")]
    [TestCase("GEOGCS[\"ED50\",DATUM[\"European_Datum_1950\",SPHEROID[\"International 1924\",6378388,297]],UNIT[\"degree\",0.0174532925199433]]")]
    public void Another_datum_is_refused(string prj)
        => Assert.That(() => MapProjection.FromPrj(prj), Throws.TypeOf<RateMapException>());

    // ---- A shapefile written here: squares of 100 m in Lambert-93 ----

    private const double X0 = 540000, Y0 = 6570000;

    private static byte[] Shp(params (double X, double Y)[] squares)
    {
        var body = new MemoryStream();
        void Be(int v) { var b = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(b, v); body.Write(b); }
        void Le(int v) => body.Write(BitConverter.GetBytes(v));
        void Db(double v) => body.Write(BitConverter.GetBytes(v));
        Be(9994); for (int i = 0; i < 5; i++) Be(0);
        Be((100 + squares.Length * 136) / 2); Le(1000); Le(5);
        Db(X0); Db(Y0); Db(X0 + 300); Db(Y0 + 100); for (int i = 0; i < 4; i++) Db(0);
        int n = 0;
        foreach (var (x, y) in squares)
        {
            Be(++n); Be(64); Le(5);
            Db(x); Db(y); Db(x + 100); Db(y + 100);
            Le(1); Le(5); Le(0);
            foreach (var (dx, dy) in new[] { (0, 0), (0, 100), (100, 100), (100, 0), (0, 0) }) { Db(x + dx); Db(y + dy); }
        }
        return body.ToArray();
    }

    private static byte[] Dbf(params string[] doses)
    {
        var b = new MemoryStream();
        var head = new byte[32]; head[0] = 3;
        BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(4), doses.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(8), 32 + 3 * 32 + 1);
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(10), 1 + 5 + 10 + 8);
        b.Write(head);
        foreach (var (name, type, length) in new[] { ("ID", 'N', 5), ("DOSE_KG", 'N', 10), ("NOM", 'C', 8) })
        {
            var f = new byte[32];
            Encoding.ASCII.GetBytes(name).CopyTo(f, 0); f[11] = (byte)type; f[16] = (byte)length;
            b.Write(f);
        }
        b.WriteByte(0x0D);
        for (int i = 0; i < doses.Length; i++) b.Write(Encoding.ASCII.GetBytes($" {i + 1,5}{doses[i],10}zone{i,-4}"));
        return b.ToArray();
    }

    private static (string, byte[])[] Files(params string[] doses) => new[]
    {
        ("carte.shp", Shp(Enumerable.Range(0, doses.Length).Select(i => (X0 + 100.0 * i, Y0)).ToArray())),
        ("carte.dbf", Dbf(doses)), ("carte.prj", Encoding.ASCII.GetBytes(L93)),
    };

    private static (double Lat, double Lon) At(double x, double y) => MapProjection.Lambert93.ToWgs84(x, y);

    [Test]
    public void A_shapefile_is_read_with_its_dose_and_its_empty_zones()
    {
        var map = RateMapReader.Read(Files("120.50", "", "80"));
        Assert.That(map.Columns, Is.EqualTo(new[] { "ID", "DOSE_KG" }), "the text column is left out");
        Assert.That(map.Columns[map.GuessColumn()], Is.EqualTo("DOSE_KG"));
        Assert.That(map.Zones.Select(z => z.Values[1]), Is.EqualTo(new double?[] { 120.5, null, 80 }));
        var o = At(X0, Y0);
        var placed = map.Place(o.Lat, o.Lon);
        Assert.That(placed.ZoneAt(50, 50), Is.EqualTo(0));
        Assert.That(placed.ZoneAt(150, 50), Is.EqualTo(1));
        Assert.That(placed.ZoneAt(250, 50), Is.EqualTo(2));
        Assert.That(placed.ZoneAt(50, -50), Is.EqualTo(-1));
    }

    [Test]
    public void It_reads_back_what_it_saved_and_a_zip()
    {
        var zip = new MemoryStream();
        using (var z = new System.IO.Compression.ZipArchive(zip, System.IO.Compression.ZipArchiveMode.Create, true))
            foreach (var (name, bytes) in Files("10", "20")) { using var s = z.CreateEntry("dossier/" + name).Open(); s.Write(bytes); }
        var map = RateMapReader.Read(new[] { ("carte.zip", zip.ToArray()) });
        var saved = new MemoryStream();
        map.Write(saved);
        saved.Position = 0;
        var back = RateMapData.Read(saved);
        Assert.That(back.Zones.Select(z => z.Values[1]), Is.EqualTo(new double?[] { 10, 20 }));
        Assert.That(back.Zones[1].Rings[0][0], Is.EqualTo(map.Zones[1].Rings[0][0]).Within(1e-8));
    }

    [Test]
    public void A_geojson_with_a_hole_is_read()
    {
        const string json = """{"type":"FeatureCollection","features":[{"type":"Feature","properties":{"dose":"12,5"},"geometry":{"type":"Polygon","coordinates":[[[0.9,46.2],[0.904,46.2],[0.904,46.204],[0.9,46.204],[0.9,46.2]],[[0.901,46.201],[0.902,46.201],[0.902,46.202],[0.901,46.202],[0.901,46.201]]]}}]}""";
        var placed = RateMapReader.Read(new[] { ("c.geojson", Encoding.UTF8.GetBytes(json)) }).Place(46.2015, 0.9015);
        Assert.That(placed.ZoneAt(0, 0), Is.EqualTo(-1), "in the hole");
        Assert.That(placed.ZoneAt(100, 100), Is.EqualTo(0));
        Assert.That(placed.Data.Zones[0].Values[0], Is.EqualTo(12.5));
    }

    [Test]
    public void What_is_not_sure_is_refused()
    {
        string Code(params (string, byte[])[] f) => Assert.Throws<RateMapException>(() => RateMapReader.Read(f))!.Code;
        var files = Files("10", "20");
        Assert.That(Code(files[0]), Is.EqualTo("dbf"));
        Assert.That(Code(files[0], ("carte.dbf", Dbf("10"))), Is.EqualTo("damaged"), "a table with fewer rows");
        Assert.That(Code((files[0].Item1, files[0].Item2[..300]), files[1]), Is.EqualTo("damaged"));
        Assert.That(Code(("x.pdf", new byte[10])), Is.EqualTo("format"));
        Assert.That(RateMapReader.Read(new[] { files[0], files[1] }).Zones[0].Rings[0][1], Is.EqualTo(46.2109230858).Within(1e-6), "no .prj: Lambert-93 can be told");
    }

    // ---- The sender ----

    private sealed class Rig : IDisposable
    {
        public readonly IUdpCommunicationService Udp = Substitute.For<IUdpCommunicationService>();
        public readonly IFieldService Fields = Substitute.For<IFieldService>();
        public readonly List<byte[]> Sent = new();
        public readonly RateMapService Service;
        public readonly string Dir = Directory.CreateTempSubdirectory("aow-rate-").FullName;
        public long Now = 100_000;
        public bool Other;

        public Rig(params string[] doses)
        {
            Udp.IsTaskControllerHeard.Returns(true);
            Udp.When(u => u.SendToTaskController(Arg.Any<byte[]>())).Do(c => Sent.Add((byte[])c.Arg<byte[]>().Clone()));
            var o = At(X0, Y0);
            Fields.ActiveField.Returns(new Field { Name = "F", DirectoryPath = Dir, Origin = new Position { Latitude = o.Lat, Longitude = o.Lon } });
            Service = new RateMapService(Udp, Fields, () => Now, () => Other);
            _doses = doses;
        }

        public void Dispose() { Service.Dispose(); Directory.Delete(Dir, true); }

        private readonly string[] _doses;
        public static string Key(int row, int ddi) => $"A0001234567890AB-{20 + row}-{ddi}";
        private string _first = "";
        /// <summary>A command for a doser: the first of the list, unless said.</summary>
        public void Do(string cmd, string value = "", string? key = null) => Service.Command("ratemap." + cmd, (key ?? _first) + (value.Length > 0 ? "\t" + value : ""));
        public JsonElement Doser(int i = 0) => State.GetProperty("dosers")[i];
        public bool On(int i = 0) => Doser(i).GetProperty("on").GetBoolean();
        public string Notice(int i = 0) => Doser(i).GetProperty("notice").GetString()!;

        public JsonElement State => JsonDocument.Parse(Service.StateJson()).RootElement;
        public string Where => Doser().GetProperty("where").GetString()!;

        /// <summary>The TC's PGN 246: one row per element (DDI, resolved channel, state).</summary>
        public void Implements(params (int Ddi, int Mode, int Resolved, int State)[] rows)
        {
            _generation++; _last = rows;
            for (int i = 0; i < rows.Length; i++)
            {
                var b = new List<byte> { (byte)_generation, 0, (byte)i, (byte)rows.Length };
                b.AddRange(BitConverter.GetBytes(0xA0001234567890ABul));
                b.AddRange(new byte[] { (byte)(20 + i), 0, (byte)rows[i].Ddi, 0, (byte)rows[i].Mode, 0, (byte)rows[i].Resolved, (byte)rows[i].State, 0, 1, 100, 5 });
                b.AddRange("Bin 1"u8.ToArray()); b.AddRange("Semoir"u8.ToArray());
                var p = new byte[b.Count + 6];
                p[0] = 0x80; p[1] = 0x81; p[2] = 0x80; p[3] = 246; p[4] = (byte)b.Count; b.CopyTo(p, 5);
                Udp.DataReceived += Raise.EventWith(new UdpDataReceivedEventArgs { Data = p, PGN = 246 });
            }
            if (_first.Length > 0) return;
            // The first list: the first doser gets the map.
            _first = Key(0, rows[0].Ddi);
            Service.Loading.Wait();
            if (_doses.Length > 0) Assert.That(Service.Import(_first, Files(_doses)), Is.Empty);
        }
        private int _generation;
        private (int, int, int, int)[]? _last;

        /// <summary>A second later at a place, with a fix.</summary>
        public void Step(double e, double n, int ms = 1100)
        {
            Now += ms;
            if (ms <= 5000 && _last != null) Implements(_last); // the TC repeats its list every 2 s
            Service.SetPosition(true, e, n);
            Sent.Clear();
            Service.Tick();
        }

        public (int Ddi, int Value, int Channel)? Value(int? channel = null)
        {
            var p = Sent.LastOrDefault(s => s[3] == 242 && (channel == null || s[11] == channel));
            return p == null ? null : (BitConverter.ToUInt16(p, 5), BitConverter.ToInt32(p, 7), p[11]);
        }
    }

    [Test]
    public void Nothing_touches_the_implement_before_it_is_turned_on()
    {
        using var r = new Rig("100", "200");
        r.Implements((6, 0, 1, 0));
        r.Step(50, 50);
        Assert.That(r.State.GetProperty("tool").GetBoolean(), Is.True);
        Assert.That(r.Value(), Is.Null);
        var infos = r.Sent.Where(s => s[3] == 244).ToList();
        Assert.That(infos.Select(s => (int)s[5]), Is.EqualTo(new[] { 1, 2, 3, 4, 5 }));
        Assert.That(infos.All(s => s[2] == 0x70 && s[6] == 0 && s[7] == 0), "no channel in use");
    }

    [Test]
    public void No_implement_no_button()
    {
        using var r = new Rig("100");
        r.Step(50, 50);
        Assert.That(r.State.GetProperty("tool").GetBoolean(), Is.False);
        Assert.That(r.State.GetProperty("dosers").GetArrayLength(), Is.Zero);
    }

    [Test]
    public void The_dose_of_the_zone_goes_out_with_the_percentage()
    {
        using var r = new Rig("100", "200", "");
        r.Implements((6, 0, 1, 2));
        r.Do("on");
        r.Step(50, 50);
        Assert.That(r.Value(), Is.EqualTo((6, 10_000, 1)), "100 kg/ha = 10000 mg/m2");
        Assert.That(r.Sent.First(s => s[3] == 244)[6], Is.EqualTo(6), "channel 1 is a mass");
        r.Step(150, 50, 100);
        Assert.That(r.Value(), Is.EqualTo((6, 20_000, 1)), "a new zone at once");
        r.Step(150, 50, 100);
        Assert.That(r.Value(), Is.Null, "the same dose waits for its second");
        r.Do("percent", "110");
        r.Step(150, 50, 100);
        Assert.That(r.Value(), Is.EqualTo((6, 22_000, 1)));
    }

    [TestCase("L/ha", 1, 1_000_000)]
    [TestCase("kg/ha", 6, 10_000)]
    [TestCase("grains/m²", 11, 100_000)]
    [TestCase("x1000 grains/ha", 11, 10_000)]
    public void Units(string unit, int ddi, int raw)
    {
        using var r = new Rig("100");
        r.Implements((ddi, 0, 1, 2));
        r.Do("unit", unit);
        r.Do("on");
        r.Step(50, 50);
        Assert.That(r.Value(), Is.EqualTo((ddi, raw, 1)));
    }

    [Test]
    public void Where_the_map_has_no_value()
    {
        using var r = new Rig("100", "", "50");
        r.Implements((6, 0, 1, 2));
        r.Do("on");
        r.Step(150, 50);
        Assert.That((r.Where, r.Value()), Is.EqualTo(("default", ((int, int, int)?)(158, 2, 1))), "nothing to repeat yet: the implement's default");
        r.Step(50, 50);
        r.Step(150, 50);
        Assert.That((r.Where, r.Value()), Is.EqualTo(("last", ((int, int, int)?)(6, 10_000, 1))), "a zone without a value");
        r.Step(50, 500);
        Assert.That((r.Where, r.Value()), Is.EqualTo(("last", ((int, int, int)?)(6, 10_000, 1))), "off the map");
        r.Do("percent", "50");
        r.Do("manual", "70");
        r.Do("noValue", "Manual");
        r.Step(150, 50);
        Assert.That((r.Where, r.Value()), Is.EqualTo(("manual", ((int, int, int)?)(6, 7_000, 1))), "as typed, without the percentage");
        r.Do("noValue", "Zero");
        r.Step(150, 50);
        Assert.That((r.Where, r.Value()), Is.EqualTo(("zero", ((int, int, int)?)(6, 0, 1))));
        r.Step(250, 50);
        Assert.That((r.Where, r.Value()), Is.EqualTo(("map", ((int, int, int)?)(6, 2_500, 1))));
    }

    [Test]
    public void Off_hands_the_implement_its_own_rate_back()
    {
        using var r = new Rig("100");
        r.Implements((6, 0, 1, 2));
        r.Do("on");
        r.Step(50, 50);
        r.Do("off");
        r.Step(50, 50, 100);
        Assert.That(r.Value(), Is.EqualTo((158, 0, 1)));
        r.Step(50, 50, 6000);
        r.Step(50, 50, 2100);
        Assert.That(r.Value(), Is.Null);
        Assert.That(r.Sent.First(s => s[3] == 244)[6], Is.Zero);
    }

    [Test]
    public void No_position_no_dose()
    {
        using var r = new Rig("100");
        r.Implements((6, 0, 1, 2));
        r.Do("on");
        r.Step(50, 50);
        r.Now += 3500; r.Sent.Clear(); r.Service.Tick();
        Assert.That((r.Where, r.Value()), Is.EqualTo(("gps", ((int, int, int)?)null)));
    }

    [Test]
    public void It_stops_when_the_implement_or_the_field_is_gone()
    {
        using var r = new Rig("100");
        r.Implements((6, 0, 1, 2));
        r.Do("on");
        r.Step(50, 50);
        r.Step(50, 50, 10_000);
        Assert.That(r.On(), Is.True, "a task controller restarting");
        r.Step(50, 50, 6_000);
        r.Implements((6, 0, 1, 2));
        Assert.That((r.On(), r.Notice()), Is.EqualTo((false, "gone")));

        r.Do("on");
        Assert.That(r.On(), Is.True);
        r.Fields.ActiveFieldChanged += Raise.Event<EventHandler<Field?>>(r.Fields, null);
        Assert.That(r.On(), Is.False);
        r.Step(50, 50, 100);
        Assert.That(r.Value(), Is.EqualTo((158, 0, 1)), "handed back though the field is closed");
    }

    [Test]
    public void RateController_beside_it_keeps_the_task_controller()
    {
        using var r = new Rig("100");
        r.Implements((6, 0, 1, 2));
        r.Do("on");
        r.Step(50, 50);
        r.Other = true;
        r.Step(50, 50, 5000);
        Assert.That(r.Sent, Is.Empty);
        Assert.That(r.Notice(), Is.EqualTo("other"));
    }

    [Test]
    public void Of_two_bins_only_the_one_turned_on_gets_the_dose()
    {
        using var r = new Rig("100");
        r.Implements((6, 0, 0, 0), (6, 1, 1, 2));
        r.Do("on");
        r.Step(50, 50);
        Assert.That(r.Value(), Is.Null, "the other one is still on the channel");
        Assert.That(r.Sent.Where(s => s[3] == 247).Select(s => ((int)s[13], (int)s[17], (int)s[18])), Is.EqualTo(new[] { (20, 1, 1), (21, 2, 0) }));
        r.Implements((6, 1, 1, 1), (6, 2, 0, 0));
        r.Step(50, 50);
        Assert.That(r.Value(), Is.EqualTo((6, 10_000, 1)));
    }

    [Test]
    public void Three_dosers_each_with_its_own_map()
    {
        using var r = new Rig("100", "200");                         // fertiliser, kg/ha
        (int, int, int, int)[] off = { (6, 0, 0, 0), (11, 0, 0, 0), (6, 0, 0, 0) }, on = { (6, 1, 1, 2), (11, 0, 2, 2), (6, 1, 3, 2) };
        r.Implements(off);
        string seed = Rig.Key(1, 11), micro = Rig.Key(2, 6);
        Assert.That(r.Service.Import(seed, Files("8", "9")), Is.Empty);
        Assert.That(r.Service.Import(micro, Files("12", "")), Is.Empty);
        r.Do("unit", "grains/m²", seed);
        r.Do("percent", "50", micro);
        r.Do("noValue", "Zero", micro);
        r.Do("on"); r.Do("on", key: seed); r.Do("on", key: micro);
        r.Step(50, 50);
        Assert.That(r.Sent.Where(s => s[3] == 244).Select(s => (int)s[6]), Is.EqualTo(new[] { 6, 11, 6, 0, 0 }));
        Assert.That(r.Sent.Where(s => s[3] == 247).Select(s => ((int)s[13], (int)s[17], (int)s[18])), Is.EqualTo(new[] { (20, 1, 1), (22, 1, 3) }),
            "the two masses are told apart; the only count finds its channel");
        r.Implements(on);
        r.Step(50, 50);
        Assert.That((r.Value(1), r.Value(2), r.Value(3)), Is.EqualTo(((6, 10_000, 1), (11, 8_000, 2), (6, 600, 3))));
        r.Step(150, 50);
        Assert.That((r.Value(1), r.Value(2), r.Value(3)), Is.EqualTo(((6, 20_000, 1), (11, 9_000, 2), (6, 0, 3))));

        r.Do("off", key: seed);
        r.Step(150, 50);
        Assert.That((r.Value(1), r.Value(2), r.Value(3)), Is.EqualTo(((6, 20_000, 1), (158, 0, 2), (6, 0, 3))), "one off, the others go on");
        r.Service.Command("ratemap.allOff", "");
        Assert.That((r.On(0), r.On(1), r.On(2)), Is.EqualTo((false, false, false)));
    }

    [Test]
    public void The_sixth_doser_waits()
    {
        using var r = new Rig("100");
        r.Implements(Enumerable.Repeat((6, 0, 0, 0), 6).ToArray());
        for (int i = 0; i < 6; i++)
        {
            if (i > 0) Assert.That(r.Service.Import(Rig.Key(i, 6), Files("100")), Is.Empty);
            r.Do("on", key: Rig.Key(i, 6));
        }
        Assert.That((r.On(4), r.On(5), r.Notice(5)), Is.EqualTo((true, false, "channels")));
    }

    [Test]
    public void The_map_and_its_settings_come_back_with_the_field_and_it_stays_off()
    {
        using var r = new Rig("100", "200");
        r.Implements((6, 0, 1, 2));
        r.Do("percent", "90");
        r.Do("noValue", "Zero");
        r.Do("on");
        var field = r.Fields.ActiveField;
        r.Fields.ActiveFieldChanged += Raise.Event<EventHandler<Field?>>(r.Fields, null);
        Assert.That(r.Doser().TryGetProperty("map", out _), Is.False);
        r.Fields.ActiveFieldChanged += Raise.Event<EventHandler<Field?>>(r.Fields, field);
        r.Service.Loading.Wait();
        var s = r.Doser();
        Assert.That((s.GetProperty("on").GetBoolean(), s.GetProperty("percent").GetDouble(), s.GetProperty("noValue").GetString(), s.GetProperty("map").GetProperty("zones").GetInt32()),
            Is.EqualTo((false, 90.0, "Zero", 2)));
    }

    [Test]
    public void A_map_far_from_the_field_is_refused()
    {
        using var r = new Rig();
        r.Fields.ActiveFieldChanged += Raise.Event<EventHandler<Field?>>(r.Fields, new Field { Name = "G", DirectoryPath = r.Dir, Origin = new Position { Latitude = 45, Longitude = 3 } });
        r.Implements((6, 0, 0, 0));
        Assert.That(r.Service.Import(Rig.Key(0, 6), Files("100")), Is.EqualTo("far"));
    }
}
