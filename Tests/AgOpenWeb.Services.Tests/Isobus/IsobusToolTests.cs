// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Isobus;
using AgOpenWeb.Services.Section;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.Isobus;

/// <summary>The ISOBUS implement's description read, turned into a tool, and that tool made once (lud86 fork).</summary>
[TestFixture]
[NonParallelizable] // the section map and shift are the app's own
public class IsobusToolTests
{
    // ---- A description, as the implement sends it ----

    internal sealed class Pool
    {
        private readonly MemoryStream _b = new();
        private int _id = 1, _number;
        public Pool(ulong name, string designator, bool v4 = true)
        {
            Head("DVC", 0); Text(designator); Text("1.0"); _b.Write(BitConverter.GetBytes(name)); Text("SN"); _b.Write(new byte[14]);
            if (v4) Text("ext");
        }
        private void Head(string tag, int id) { _b.Write(Encoding.ASCII.GetBytes(tag)); U16(id); }
        private void U16(int v) { var b = new byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(b, (ushort)v); _b.Write(b); }
        private void Text(string s) { var b = Encoding.UTF8.GetBytes(s); _b.WriteByte((byte)b.Length); _b.Write(b); }
        public int Element(int type, string text, int parent, params (int Ddi, int Value)[] says)
        {
            var ids = says.Select(p =>
            {
                Head("DPT", ++_id); U16(p.Ddi); _b.Write(BitConverter.GetBytes(p.Value)); Text("p"); U16(0xFFFF);
                return _id;
            }).ToList();
            Head("DPD", ++_id); U16(141); _b.WriteByte(1); _b.WriteByte(8); Text("state"); U16(0xFFFF);
            ids.Add(_id);
            Head("DVP", ++_id); _b.Write(new byte[9]); Text("m");
            int id = ++_id;
            Head("DET", id); _b.WriteByte((byte)type); Text(text); U16(_number++); U16(parent); U16(ids.Count);
            foreach (int i in ids) U16(i);
            return id;
        }
        public Pool Boom(int root, string name, int x, params int[] widths)
        {
            int f = Element(2, name, root, (134, x), (67, widths.Sum())), left = -widths.Sum() / 2;
            foreach (int w in widths) { Element(4, "s", f, (134, x), (135, left + w / 2), (67, w)); left += w; }
            return this;
        }
        public byte[] Bytes => _b.ToArray();
    }

    private static ImplementLayout Layout(Pool p) => ImplementLayout.From(ImplementPool.Parse(p.Bytes));
    private static int[] Eight => Enumerable.Repeat(750, 8).ToArray();

    [TestCase(true)]
    [TestCase(false)]
    public void A_sprayer_with_one_boom_is_read_as_it_is(bool v4)
    {
        var p = new Pool(42, "Pulvé", v4);
        int root = p.Element(1, "d", 0);
        p.Element(6, "c", root, (157, 3), (134, 0));
        p.Boom(root, "Rampe", -1800, 6000, 3000, 6000);
        var pool = ImplementPool.Parse(p.Bytes);
        var l = ImplementLayout.From(pool);
        Assert.Multiple(() =>
        {
            Assert.That((pool.Name, pool.Designator, pool.SectionCount), Is.EqualTo((42UL, "Pulvé", 3)));
            Assert.That(l.Widths, Is.EqualTo(new[] { 6.0, 3, 6 }));
            Assert.That((l.Offset, l.Mount, l.FromHitch), Is.EqualTo((0.0, "rear", 1.8)));
            Assert.That(l.Map, Is.Null);
            Assert.That(l.Notes, Is.Empty);
        });
    }

    [Test]
    public void Products_over_each_other_make_one_width_and_each_section_follows_its_strips()
    {
        var p = new Pool(1, "Semoir");
        int root = p.Element(1, "d", 0);
        p.Boom(root, "Engrais", -1500, 3000, 3000).Boom(root, "Graine", -2500, Eight);
        var l = Layout(p);
        Assert.That(l.Width, Is.EqualTo(6).Within(1e-9));
        Assert.That(l.Widths, Has.Count.EqualTo(8));
        Assert.That(l.Map, Is.EqualTo(new ulong[] { 0x0F, 0xF0, 1, 2, 4, 8, 16, 32, 64, 128 }));
        Assert.That(l.Notes, Is.EqualTo(new[] { ImplementLayout.NoteHitch }));
        IsobusSectionMap.Set(l.Map);
        try
        {
            Assert.That(IsobusSectionMap.Apply(0b0000_0001), Is.EqualTo(0b00_0000_0101UL));
            Assert.That(IsobusSectionMap.Apply(0xFF), Is.EqualTo(0x3FFUL));
            Assert.That(IsobusSectionMap.Apply(0), Is.Zero);
        }
        finally { IsobusSectionMap.Set(null); }
        Assert.That(IsobusSectionMap.Apply(5), Is.EqualTo(5UL));
    }

    [Test]
    public void Sections_listed_from_right_to_left_are_turned_round()
    {
        var p = new Pool(1, "x");
        int f = p.Element(2, "f", p.Element(1, "d", 0));
        p.Element(4, "right", f, (135, 2000), (67, 2000)); p.Element(4, "left", f, (135, -1000), (67, 4000));
        var l = Layout(p);
        Assert.That(l.Widths, Is.EqualTo(new[] { 4.0, 2 }));
        Assert.That(l.Map, Is.EqualTo(new ulong[] { 2, 1 }));
    }

    [Test]
    public void A_towed_or_front_tool_off_centre()
    {
        var p = new Pool(1, "x");
        int root = p.Element(1, "d", 0);
        p.Element(6, "c", root, (157, 1), (134, 4200));
        int f = p.Element(2, "f", root);
        p.Element(4, "s", f, (134, -800), (135, 500), (67, 3000));
        var l = Layout(p);
        Assert.That((l.Mount, l.TrailingHitch, l.ToolToPivot, l.Offset), Is.EqualTo(("trailing", 4.2, 0.8, 0.5)));
        p = new Pool(1, "x");
        p.Boom(p.Element(1, "d", 0), "f", 1500, 6000);
        l = Layout(p);
        Assert.That((l.Mount, l.FromHitch), Is.EqualTo(("front", 1.5)));
    }

    [Test]
    public void What_is_not_said_is_noted()
    {
        var p = new Pool(1, "x");
        int f = p.Element(2, "f", p.Element(1, "d", 0));
        for (int i = 0; i < 4; i++) p.Element(4, "s", f);
        var l = Layout(p);
        Assert.That(l.Widths, Has.Count.EqualTo(4));
        Assert.That(l.Notes, Is.EquivalentTo(new[] { ImplementLayout.NoteWidth, ImplementLayout.NoteHitch, ImplementLayout.NoteLength }));
    }

    [Test]
    public void A_damaged_description_is_refused_at_any_length()
    {
        var p = new Pool(1, "x"); p.Boom(p.Element(1, "d", 0), "f", 0, Eight);
        var all = p.Bytes;
        for (int n = 0; n < all.Length; n++)
            try { ImplementPool.Parse(all.AsSpan(0, n)); } catch (InvalidDataException) { }
        Assert.That(() => ImplementPool.Parse(all.AsSpan(0, all.Length - 3)), Throws.TypeOf<InvalidDataException>());
    }

    // ---- The tool made once ----

    private sealed class Tools : ToolProfileService { public Tools(string dir) : base(NullLogger<ToolProfileService>.Instance, dir) { } }
    private string _dir = "";
    private ToolProfileService _tools = null!;
    private ConfigurationStore _store = null!;
    private IConfigurationService _config = null!;
    private IUdpCommunicationService _udp = null!;
    private IsobusToolService.Activity _activity;
    private long _now;
    private LiveGeometry _live = null!;
    private readonly List<IsobusToolService> _made = new();

    [SetUp]
    public void SetUp()
    {
        _dir = Directory.CreateTempSubdirectory().FullName;
        _tools = new Tools(Path.Combine(_dir, "Tools"));
        Directory.CreateDirectory(_tools.ToolsDirectory);
        _store = new ConfigurationStore { ActiveToolProfileName = "Default", ActiveVehicleProfileName = "T8" };
        _config = Substitute.For<IConfigurationService>();
        _config.LoadProfiles(default!, default!).ReturnsForAnyArgs(c => { _tools.Load(c.ArgAt<string>(1), _store); _store.ActiveToolProfileName = c.ArgAt<string>(1); return true; });
        _udp = Substitute.For<IUdpCommunicationService>();
        _activity = IsobusToolService.Activity.Idle;
        _now = 100000;
        _live = new LiveGeometry(() => _now);
    }

    [TearDown]
    public void TearDown() { foreach (var s in _made) s.Dispose(); _made.Clear(); Directory.Delete(_dir, true); }

    private IsobusToolService Service()
    {
        var s = new IsobusToolService(_udp, _tools, _config, _store, () => _activity, a => a(), _dir, Path.Combine(_dir, "tc"), () => _now, _live);
        _made.Add(s);
        return s;
    }

    private void Write(ulong name, int[] widths, string designator = "Semoir 6/m")
    {
        var p = new Pool(name, designator);
        p.Boom(p.Element(1, "d", 0), "f", -1500, widths);
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "tc", name.ToString(System.Globalization.CultureInfo.InvariantCulture))).FullName;
        File.WriteAllBytes(Path.Combine(folder, "L.ddop"), p.Bytes);
        File.SetLastWriteTimeUtc(Path.Combine(folder, "L.ddop"), DateTime.UtcNow.AddSeconds(name + (ulong)_now / 1000));
    }

    private void Run(IsobusToolService s, int sections, int ms = 4000, Action<int>? before = null)
    {
        for (int t = 0; t < ms; t += 500)
        {
            _now += 500;
            var data = new byte[8 + (sections + 7) / 8];
            data[0] = 0x80; data[1] = 0x81; data[2] = 0x80; data[3] = 0xF0; data[4] = (byte)(2 + (sections + 7) / 8); data[6] = (byte)sections;
            _udp.DataReceived += Raise.EventWith(new UdpDataReceivedEventArgs { Data = data, PGN = 0xF0 });
            before?.Invoke(t / 500);
            s.Tick();
        }
    }

    [Test]
    public void The_tool_is_made_once_kept_with_the_operators_changes_and_picked_again()
    {
        Write(7, Eight);
        var s = Service();
        Run(s, 8);
        Assert.That(_store.ActiveToolProfileName, Is.EqualTo("Semoir 6-m"));
        Assert.That((_store.NumSections, _store.ActualToolWidth, _store.Tool.WorkingPointFromHitch), Is.EqualTo((8, 6.0, 1.5)));

        // The operator's own setting, another tool since, then the implement again.
        _store.Tool.LookAheadOnSetting = 3; _tools.Save("Semoir 6-m", _store);
        Run(s, 0, 7000);
        _store.ActiveToolProfileName = "Default"; _store.Tool.LookAheadOnSetting = 1;
        Write(7, Eight);
        s = Service(); // another start of the app
        Run(s, 8);
        Assert.That(_store.ActiveToolProfileName, Is.EqualTo("Semoir 6-m"));
        Assert.That(_store.Tool.LookAheadOnSetting, Is.EqualTo(3));
        Assert.That(_tools.GetAvailableProfiles(), Has.Count.EqualTo(1));
    }

    [Test]
    public void Nothing_changes_by_itself_with_a_field_open_and_a_tool_chosen_by_hand_stays()
    {
        Write(7, Eight);
        _activity = IsobusToolService.Activity.FieldOpen;
        var s = Service();
        Run(s, 8);
        Assert.That(_store.ActiveToolProfileName, Is.EqualTo("Default"));
        Assert.That(s.StateJson(), Does.Contain("\"waiting\":true"));
        _activity = IsobusToolService.Activity.Working; s.Command("isotool.use");
        Assert.That(_store.ActiveToolProfileName, Is.EqualTo("Default"));
        _activity = IsobusToolService.Activity.FieldOpen; s.Command("isotool.use");
        Assert.That(_store.ActiveToolProfileName, Is.EqualTo("Semoir 6-m"));
        _activity = IsobusToolService.Activity.Idle; _store.ActiveToolProfileName = "Charrue";
        Run(s, 8, 9000);
        Run(s, 0, 2000); Run(s, 8); // the task controller's short silence is no new connection
        Assert.That(_store.ActiveToolProfileName, Is.EqualTo("Charrue"));
    }

    [Test]
    public void A_changed_description_is_offered_not_taken()
    {
        Write(7, Eight);
        Run(Service(), 8);
        _store.Tool.LookAheadOnSetting = 3; _tools.Save("Semoir 6-m", _store);
        Write(7, new[] { 3000, 3000, 3000 });
        var s = Service();
        Run(s, 3);
        Assert.That(s.StateJson(), Does.Contain("\"changed\":true"));
        Assert.That(_store.NumSections, Is.EqualTo(8));
        s.Command("isotool.update");
        Assert.That((_store.NumSections, _store.Tool.LookAheadOnSetting), Is.EqualTo((3, 3.0)));
        Assert.That(s.StateJson(), Does.Contain("\"changed\":false"));
    }

    [Test]
    public void A_renamed_tool_stays_the_implements_and_two_implements_with_one_name_get_two()
    {
        Write(7, Eight);
        var s = Service();
        Run(s, 8);
        _tools.Rename("Semoir 6-m", "Mon semoir"); _store.ActiveToolProfileName = "Mon semoir"; s.Renamed("Semoir 6-m", "Mon semoir");
        s = Service(); Run(s, 8);
        Assert.That(_tools.GetAvailableProfiles(), Is.EqualTo(new[] { "Mon semoir" }));
        Write(9, Eight); _now += 60000;
        s = Service(); Run(s, 8);
        Assert.That(_store.ActiveToolProfileName, Is.EqualTo("Semoir 6-m"));
        Assert.That(_tools.GetAvailableProfiles(), Has.Count.EqualTo(2));
    }

    [TestCase(10, 0b101UL)] // every section of the implement asked for: ours are turned into its own
    [TestCase(8, 0b1UL)]    // the task controller groups them itself
    public void Sections_are_turned_only_for_a_task_controller_that_asks_for_them_all(int count, ulong sent)
    {
        var p = new Pool(7, "Semoir");
        int root = p.Element(1, "d", 0);
        p.Boom(root, "Engrais", -1500, 3000, 3000).Boom(root, "Graine", -1500, Eight);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(_dir, "tc", "7")).FullName, "L.ddop"), p.Bytes);
        Run(Service(), count);
        Assert.That(_store.NumSections, Is.EqualTo(8));
        Assert.That(IsobusSectionMap.Apply(1), Is.EqualTo(sent));
    }

    // Ludovic's Amazone ZA-TS: a left and a right half of eight sections, no size nor place in the description.
    [TestCase(true)]
    [TestCase(false)]
    public void A_spreader_takes_the_width_it_told_the_task_controller(bool said)
    {
        var p = new Pool(7, "ZA-TS");
        int root = p.Element(1, "d", 0);
        p.Element(6, "c", root, (157, 3));
        foreach (var side in new[] { "gauche", "droite" })
        {
            int half = p.Element(2, side, root);
            for (int i = 0; i < 8; i++) p.Element(4, "s", half);
        }
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(_dir, "tc", "7")).FullName, "L.ddop"), p.Bytes);
        var s = Service();
        Run(s, 16, 1000);
        var text = Encoding.UTF8.GetBytes("Implement: ZA-TS (16 sections, 36.00 m)");
        if (said) _udp.DataReceived += Raise.EventWith(new UdpDataReceivedEventArgs { PGN = 0xDD, Data = new byte[] { 0x80, 0x81, 0x80, 0xDD, (byte)(text.Length + 2), 5, 0 }.Concat(text).Append((byte)0).ToArray() });
        Run(s, 16, 10000);
        Assert.That(_store.ActiveToolProfileName, Is.EqualTo("ZA-TS"));
        Assert.That((_store.NumSections, _store.ActualToolWidth, _store.Tool.IsToolRearFixed), Is.EqualTo((16, said ? 36.0 : 16.0, true)));
        Assert.That(s.StateJson().Contains("\"width\"]") || s.StateJson().Contains("[\"width\""), Is.EqualTo(!said));
        // The app started again after the task controller: no width said, the tool as it was.
        s = Service(); Run(s, 16, 12000);
        Assert.That(s.StateJson(), Does.Contain("\"changed\":false"));
        Assert.That(_store.ActualToolWidth, Is.EqualTo(said ? 36.0 : 16.0));
    }

    // What Ludovic's ZA-TS sent on 26/12/2026, two fertilisers one after the other.
    private static readonly int[] Yara = { -15132, -16592, -17844, -18886, -19721, -20346, -20764, -20972 };
    private static readonly int[] Potash = { -8093, -9893, -11436, -12722, -13750, -14522, -15036, -15294 };

    private void Say(int element, int ddi, int value, byte from = 0xA0, byte command = 3)
    {
        var d = new byte[8];
        d[0] = (byte)(element << 4 | command); d[1] = (byte)(element >> 4);
        BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(2), (ushort)ddi); BinaryPrimitives.WriteInt32LittleEndian(d.AsSpan(4), value);
        _live.Heard(0x0CCB8100u | from, d, true);
    }

    [Test]
    public void A_spreaders_pattern_moves_its_sections_with_the_fertiliser()
    {
        var p = new Pool(7, "ZA-TS");
        int root = p.Element(1, "d", 0);
        p.Element(6, "c", root, (157, 3));
        var numbers = new List<int>();
        int n = 2;
        foreach (var side in new[] { "gauche", "droite" })
        {
            int half = p.Element(2, side, root); n++;
            for (int i = 0; i < 8; i++) { p.Element(4, "s", half); numbers.Add(n++); }
        }
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(_dir, "tc", "7")).FullName, "L.ddop"), p.Bytes);
        void Pattern(int[] x)
        {
            for (int i = 0; i < 16; i++) { Say(numbers[i], 134, x[i < 8 ? i : 15 - i]); Say(numbers[i], 135, -16875 + 2250 * i); Say(numbers[i], 67, 2250); }
        }
        var s = Service();
        // It says its places over and over while it connects, some still wrong: no tool yet.
        Run(s, 16, 6000, i => { Pattern(Yara); Say(numbers[3], 135, i % 2 == 0 ? 0 : 500); });
        Assert.That(s.StateJson(), Does.Contain("\"link\":\"reading\""));
        Assert.That(Directory.GetFiles(_dir, "ZA-TS*.json", SearchOption.AllDirectories), Is.Empty);
        Pattern(Yara);
        Run(s, 16);
        Assert.That((_store.NumSections, _store.ActualToolWidth, _store.Tool.Offset, _store.Tool.WorkingPointFromHitch), Is.EqualTo((16, 36.0, 0.0, 0.0)));
        Assert.That(SectionShift.Ahead, Has.Length.EqualTo(16));
        Assert.That((SectionShift.Of(0), SectionShift.Of(7), SectionShift.Of(8), SectionShift.Of(15), SectionShift.Of(16)), Is.EqualTo((-15.132, -20.972, -20.972, -15.132, 0.0)));
        Assert.That(s.StateJson(), Does.Contain("\"pattern\":{\"near\":15.1,\"far\":21,\"moved\":0}").And.Contain("\"changed\":false").And.Contain("\"notes\":[]"));

        _store.Tool.WorkingPointFromHitch = 1; // the operator's correction: the tool and its whole pattern 1 m further back
        Pattern(Potash);
        Say(numbers[0], 134, -999, command: 2); // a request, not a value
        Say(numbers[0], 134, -999, from: 0x81); // another address
        _live.Heard(0x18EEFFA0, BitConverter.GetBytes(7UL), true);
        Pattern(Potash);
        Run(s, 16, 500);
        Assert.That((SectionShift.Of(0), SectionShift.Of(7)), Is.EqualTo((-8.093, -15.294)));
        Assert.That(s.StateJson(), Does.Contain("\"moved\":1}"));

        // Headland control along a border, as the ZA-TS said it: the left half 22 m wide in place of 18.
        void Left(double w) { for (int i = 0; i < 8; i++) { Say(numbers[i], 135, (int)(-w * 1000 * (7.5 - i))); Say(numbers[i], 67, (int)(w * 1000)); } }
        Say(2, 205, 1000); Say(2, 206, 1300);
        Left(2.75); s.Tick();
        Assert.That(SectionShift.Edges, Is.Null, "still being said");
        Run(s, 16, 500);
        Assert.That(SectionShift.Edges, Has.Length.EqualTo(16));
        Assert.That((SectionShift.Edges![0], SectionShift.Edges[7], SectionShift.Edges[15]), Is.EqualTo(((-22.0, -19.25), (-2.75, 0.0), (15.75, 18.0))));
        Assert.That((_store.ActualToolWidth, _store.Tool.Offset), Is.EqualTo((36.0, 0.0)), "the passes stay 36 m apart");
        Assert.That(s.StateJson(), Does.Contain("\"changed\":false").And.Contain("\"sides\":{\"left\":22,\"right\":18}").And.Contain("\"delays\":{\"on\":1,\"off\":1.3"));
        Left(2.25); Run(s, 16, 500);
        Assert.That(SectionShift.Edges, Is.Null, "headland control off again");

        _store.ActiveToolProfileName = "Charrue"; Run(s, 16, 500);
        Assert.That(SectionShift.Ahead, Is.Null, "another tool in use");
        _store.ActiveToolProfileName = "ZA-TS"; Run(s, 16, 500);
        Assert.That(SectionShift.Ahead, Is.Not.Null);
        Run(s, 0, 12000);
        Assert.That(SectionShift.Ahead, Is.Null, "the implement is gone");
    }

    // Ludovic's sprayer: a Müller computer that says no coupling type, its axle 5.15 m behind the coupling, the boom 2 m
    // behind the axle.
    [Test]
    public void A_sprayer_without_a_coupling_type_but_with_a_drawbar_is_towed()
    {
        var p = new Pool(9, "Arland");
        int root = p.Element(1, "d", 0);
        p.Element(6, "c", root, (157, 0), (134, 5150));
        p.Boom(root, "Rampe", -2000, Enumerable.Repeat(3000, 12).ToArray());
        var l = Layout(p);
        Assert.That((l.Mount, l.TrailingHitch, l.ToolToPivot), Is.EqualTo(("trailing", 5.15, 2.0)));
    }

    // Its opening and closing points on the terminal's page (Yara: 39 and -2, ICL TSP: 36 and 0, ICS KCL: 30 and 4), the
    // boom's place and the times to the task controller. Not named ZA-TS: only the points give the lines.
    [TestCase(39.0, -2.0, 21.75, 20.75, 1000, 1300)]
    [TestCase(30.0, 4.0, 12.75, 14.75, 1600, 1000)]
    public void A_spreaders_lines_come_from_its_switching_points(double on, double off, double opens, double closes, int onTime, int offTime)
    {
        var p = new Pool(7, "Epandeur");
        int root = p.Element(1, "d", 0);
        p.Element(6, "c", root, (157, 3));
        int half = p.Element(2, "f", root);
        for (int i = 0; i < 2; i++) p.Element(4, "s", half);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(_dir, "tc", "7")).FullName, "L.ddop"), p.Bytes);
        double furthest = Math.Max(opens, closes);
        _live.Heard(0x18EEFFA0, BitConverter.GetBytes(7UL), true);
        void Places()
        {
            for (int i = 0; i < 2; i++) { Say(3 + i, 134, -15000 - 1000 * i); Say(3 + i, 135, i == 0 ? -9000 : 9000); Say(3 + i, 67, 18000); }
            Say(2, 134, (int)(-furthest * 1000)); Say(2, 226, 0); // a working length that fits nothing: not used
            Say(2, 205, onTime); Say(2, 206, offTime);
        }
        void Point(int number, double m, int plus)
        {
            var d = new byte[8]; d[0] = 0xA8; d[3] = 0xFF;
            BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(1), (ushort)number); BinaryPrimitives.WriteInt32LittleEndian(d.AsSpan(4), (int)(m * 10) + plus);
            _live.Heard(0x1CE726A0, d, true);
        }
        Places();
        var s = Service(); Run(s, 2, 6000);
        Assert.That(SectionShift.Opens, Is.Null, "not said yet");
        Point(347, on, 0); Point(348, off, 1000);
        Run(s, 2, 1000);
        // the sections: 15 and 16 m behind; the middle, 16 m, is where the lines are
        Assert.That((SectionShift.OpenOf(1), SectionShift.Of(1), SectionShift.OpenOf(0), SectionShift.Of(0)), Is.EqualTo((-opens, -closes, 1 - opens, 1 - closes)));
        Assert.That(SectionShift.Times, Is.EqualTo((1.0, 1.0)), "the shorter one");
        Assert.That(s.StateJson(), Does.Contain("\"lines\"").And.Contain("\"linesTimed\":false"));

        // Another start: the points are not said again, the same pattern is known.
        s.Dispose(); _live = new LiveGeometry(() => _now);
        _live.Heard(0x18EEFFA0, BitConverter.GetBytes(7UL), true); Places();
        s = Service(); Run(s, 2, 6000);
        Assert.That(SectionShift.OpenOf(1), Is.EqualTo(-opens));
        // Another fertiliser whose points aren't known: one line again, with both its times.
        Say(2, 134, -30000); Run(s, 2, 1000);
        Assert.That(SectionShift.Opens, Is.Null);
        Assert.That(SectionShift.Times, Is.EqualTo((onTime / 1000.0, Math.Min(onTime, offTime) / 1000.0)));
    }

    private ImplementPool Spreader(string name, params int[] sections)
    {
        var p = new Pool(7, name);
        int root = p.Element(1, "d", 0);
        p.Element(6, "c", root, (157, 3));
        int whole = p.Element(2, "f", root);
        foreach (int _ in sections) p.Element(4, "s", whole);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(_dir, "tc", "7")).FullName, "L.ddop"), p.Bytes);
        _live.Heard(0x18EEFFA0, BitConverter.GetBytes(7UL), true);
        for (int i = 0; i < sections.Length; i++) { Say(3 + i, 134, sections[i]); Say(3 + i, 135, i == 0 ? -9000 : 9000); Say(3 + i, 67, 18000); }
        return ImplementPool.Parse(p.Bytes);
    }

    // The working length (DDI 226) not said or wrong: the times give the distance between the lines, made at 12 km/h.
    [TestCase("ZA-TS", -21750, null, 1000, 1300, 21.75, 20.75)] // the longer time is to close: that line is the one ahead
    [TestCase("ZA-TS", -21750, -1000, 1300, 1000, 20.75, 21.75)]
    [TestCase("ZA-TS", -16750, 0, 1000, 1000, 16.75, 16.75)]    // urea, 31/12/2026
    [TestCase("ZA-TS", -16750, 0, 2200, 1000, 12.75, 16.75)]    // Nexen 42-9, the same day
    [TestCase("ZA-TS", -16750, 4000, 0, 0, null, null)]         // no times
    [TestCase("Arland", -5000, null, 1000, 500, null, null)]    // a sprayer's times are only what its valves take
    public void A_spreaders_lines_are_told_by_its_times_when_its_points_are_not_said(string name, int boom, int? length, int on, int off, double? opens, double? closes)
    {
        var pool = Spreader(name, -15000, -16000);
        Say(2, 134, boom); Say(2, 205, on); Say(2, 206, off);
        if (length is { } l) Say(2, 226, l);
        Say(21, 134, -18750); Say(22, 134, -18750); // its halves still say the fertiliser before: the whole boom counts
        Assert.That(_live.TimedLines(pool), Is.EqualTo(opens is { } o ? new LiveGeometry.Lines(o, closes!.Value) : (LiveGeometry.Lines?)null));
    }

    // Nexen 42-9 (30 / 2 m) on 31/12/2026, its page open, after urea (34 / 2): the same line furthest behind.
    [Test]
    public void The_lines_follow_the_fertiliser_with_or_without_its_page()
    {
        Spreader("ZA-TS", -15000, -16000);
        void Shown(int number, int value)
        {
            var d = new byte[8]; d[0] = 0xA8; d[3] = 0xFF;
            BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(1), (ushort)number); BinaryPrimitives.WriteInt32LittleEndian(d.AsSpan(4), value);
            _live.Heard(0x1CE726A0, d, true);
        }
        Say(2, 134, -16750); Say(2, 226, 0); Say(2, 205, 1000); Say(2, 206, 1000); Shown(348, 1020); Shown(347, 340);
        var s = Service(); Run(s, 2, 6000);
        void Lines(double opens, double closes, bool isTimed, string why)
        {
            Run(s, 2, 1000);
            Assert.That((SectionShift.OpenOf(1), SectionShift.Of(1)), Is.EqualTo((-opens, -closes)), why);
            Assert.That(SectionShift.Times, Is.EqualTo((1.0, 1.0)), why);
            Assert.That(s.StateJson(), Does.Contain("\"linesTimed\":" + (isTimed ? "true" : "false")), why);
        }
        Lines(16.75, 16.75, false, "urea, by its points");
        Say(2, 205, 2200);
        Lines(12.75, 16.75, true, "Nexen chosen, its page not opened: urea's points no longer count");
        Shown(347, 300);
        Lines(12.75, 16.75, false, "its page opened");
    }

    [Test]
    public void A_sprayers_times_are_used_with_the_operators_corrections()
    {
        Write(7, Eight);
        _live.Heard(0x18EEFFA0, BitConverter.GetBytes(7UL), true);
        var s = Service(); Run(s, 8);
        Assert.That(SectionShift.Times, Is.Null);
        Say(2, 205, 1000); Say(2, 206, 500); Run(s, 8, 1000);
        Assert.That(SectionShift.Times, Is.EqualTo((1.0, 0.5)));
        _store.Tool.OnCorrection = 200; _store.Tool.OffCorrection = -100; Run(s, 8, 500);
        Assert.That(SectionShift.Times, Is.EqualTo((1.2, 0.4)));
        _store.Tool.OffCorrection = 1500; Run(s, 8, 500);
        Assert.That(SectionShift.Times, Is.EqualTo((1.2, 1.2)), "never further ahead to close than to open");
        _store.ActiveToolProfileName = "Charrue"; Run(s, 8, 500);
        Assert.That(SectionShift.Times, Is.Null);
    }

    [Test]
    public void A_known_implements_tool_is_picked_when_it_claims_its_address()
    {
        Write(7, Eight);
        Run(Service(), 8);
        _store.ActiveToolProfileName = "Default";
        _live = new LiveGeometry(() => _now);
        var s = Service();
        s.Tick();
        Assert.That(_store.ActiveToolProfileName, Is.EqualTo("Default"));
        _live.Heard(0x18EEFFA0, BitConverter.GetBytes(7UL), true);
        s.Tick(); // no task controller heard yet
        Assert.That(_store.ActiveToolProfileName, Is.EqualTo("Semoir 6-m"));
        _store.ActiveToolProfileName = "Charrue"; s.Tick();
        Assert.That(_store.ActiveToolProfileName, Is.EqualTo("Charrue"), "once only: the operator chose another");
    }

    [Test]
    public void Without_the_description_the_screen_says_so()
    {
        var s = Service();
        Run(s, 8);
        Assert.That(s.StateJson(), Does.Contain("\"missing\""));
        Assert.That(_tools.GetAvailableProfiles(), Is.Empty);
    }
}
