// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Coverage;
using AgOpenWeb.Models.Sections;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Isobus;
using AgOpenWeb.Services.Section;
using NSubstitute;
using NUnit.Framework;
using SectionButtonState = AgOpenWeb.Services.Interfaces.SectionButtonState;

namespace AgOpenWeb.Services.Tests.Isobus;

/// <summary>A tank that feeds a planter's rows: on with the first, off with the last, and never without the planter
/// (lud86 fork; the cases of AgOpenGPS-ISOBridge).</summary>
[TestFixture]
[NonParallelizable] // the sections' shift is the app's own
public class AssociatedToolTests
{
    private AssociatedSection _tank = null!;
    private long _now;

    [SetUp]
    public void SetUp() { _tank = new AssociatedSection(); _now = 100000; SectionShift.Set(null); SectionShift.SetTimes(null); }

    [TearDown]
    public void TearDown() { SectionShift.Set(null); SectionShift.SetTimes(null); }

    private static AssociatedSection.Planter Isobus(bool open, bool connected = true, bool automatic = true) =>
        new() { IsIsobus = true, IsConnected = connected, IsAutomatic = automatic, IsAnyRowOpen = open };

    private bool Run(int ms, bool asked, AssociatedSection.Planter planter, double ahead = 1)
    {
        bool isOn = false;
        for (int i = 0; i < ms / 100; i++) { _now += 100; isOn = _tank.Update(asked, ahead, planter, _now); }
        return isOn;
    }

    [Test]
    public void Follows_what_is_asked_without_an_ISOBUS_planter()
    {
        var planter = new AssociatedSection.Planter();
        Assert.That(Run(500, false, planter), Is.False);
        Assert.That(Run(100, true, planter), Is.True);
        Assert.That(Run(60000, true, planter), Is.True);
        Assert.That(Run(100, false, planter), Is.False);
        Assert.That(_tank.Why, Is.EqualTo(AssociatedSection.Reason.NotAsked));
    }

    [Test]
    public void Opens_before_the_rows_and_closes_ahead_of_the_last()
    {
        Run(1000, false, Isobus(false));
        Assert.That(Run(100, true, Isobus(false)), Is.True, "at once, the rows are still closed");
        Assert.That(Run(2000, true, Isobus(false)), Is.True, "1 s ahead, and the time to report");
        Assert.That(Run(30000, true, Isobus(true)), Is.True);
        Assert.That(Run(100, false, Isobus(true)), Is.False);
    }

    [Test]
    public void Closes_with_a_planter_that_is_lifted_cut_or_gone()
    {
        Run(1000, false, Isobus(false));
        Assert.That(Run(3000, true, Isobus(false)), Is.False, "lifted");
        Assert.That(_tank.Why, Is.EqualTo(AssociatedSection.Reason.PlanterOff));
        Assert.That(Run(10000, true, Isobus(true)), Is.True, "lowered");
        Assert.That(Run(1000, true, Isobus(false)), Is.True);
        Assert.That(Run(100, true, Isobus(false)), Is.False, "all rows cut on it");
        Run(5000, true, Isobus(true));
        Assert.That(Run(1000, true, Isobus(false, connected: false)), Is.True, "a moment without news");
        Assert.That(Run(600, true, Isobus(false, connected: false)), Is.False);
        Assert.That(_tank.Why, Is.EqualTo(AssociatedSection.Reason.PlanterGone));
        Assert.That(new AssociatedSection().Update(true, 1, Isobus(false, connected: false), _now), Is.False, "never seen");
    }

    [Test]
    public void Follows_the_rows_of_a_planter_in_manual()
    {
        Assert.That(Run(1000, true, Isobus(false, automatic: false)), Is.False);
        Assert.That(Run(100, false, Isobus(true, automatic: false)), Is.True);
    }

    [Test]
    public void Gives_RateController_one_section()
    {
        var sections = new byte[] { 0x80, 0x81, 0x7F, 0xE5, 10, 0x0C, 0x80, 0, 0, 0, 0, 0, 0, 21, 22, 0 };
        Assert.That(AssociatedSection.ForOneSection(sections, true, 6)![..15], Is.EqualTo(new byte[] { 0x80, 0x81, 0x7F, 0xE5, 10, 1, 0, 0, 0, 0, 0, 0, 0, 21, 22 }));
        Assert.That(AssociatedSection.ForOneSection(sections, false, 6)![5], Is.EqualTo(0));
        Assert.That(sections[5], Is.EqualTo(0x0C), "the rows' message stays");
        var steer = new byte[] { 0x80, 0x81, 0x7F, 0xFE, 8, 80, 0, 1, 2, 3, 4, 0xF0, 0x0F, 0 };
        var own = AssociatedSection.ForOneSection(steer, true, 6)!;
        Assert.That(own, Is.EqualTo(new byte[] { 0x80, 0x81, 0x7F, 0xFE, 8, 80, 0, 1, 2, 3, 4, 1, 0, (byte)own.Skip(2).Take(11).Sum(b => b) }));
        var widths = new byte[39]; widths[3] = 0xEB; widths[4] = 33; widths[37] = 8;
        for (int i = 0; i < 8; i++) widths[5 + 2 * i] = 75;
        own = AssociatedSection.ForOneSection(widths, false, 6)!;
        Assert.That((own[5] + 256 * own[6], own.Skip(7).Take(30).All(b => b == 0), own[37]), Is.EqualTo((600, true, (byte)1)));
        Assert.That(AssociatedSection.ForOneSection(new byte[] { 0x80, 0x81, 0x7F, 0xEF, 8, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, true, 6), Is.Null);
    }

    // ---- In the field, with the real section control ----

    private readonly HashSet<int> _worked = new(); // strips of ground already worked, by row
    private ConfigurationStore _store = null!;

    // Three rows of 2 m going north through a field from 0 to 100 m; worked ground by row, from 40 m on.
    private SectionControlService Field()
    {
        _store = new ConfigurationStore { NumSections = 3 };
        for (int i = 0; i < 3; i++) _store.Tool.SetSectionWidth(i, 200);
        var t = _store.Tool;
        t.Offset = 0; t.LookAheadOnSetting = t.LookAheadOffSetting = t.TurnOffDelay = 0; t.SlowSpeedCutoff = 1; t.IsSectionOffWhenOut = true; t.IsHeadlandSectionControl = false;
        var map = Substitute.For<ICoverageMapService>();
        map.GetSegmentCoverageMulti(default, default, default, default, default).ReturnsForAnyArgs(c =>
        {
            var at = c.ArgAt<Vec2>(0);
            int row = (int)Math.Round(at.Easting / 2) + 1;
            CoverageResult At(Vec2 there) => _worked.Contains(row) && there.Northing > 40 ? new CoverageResult(1, true, true, 0) : new CoverageResult(0, false, false, 0);
            return (At(at), At(c.ArgAt<(Vec2, double)>(3).Item1), At(c.ArgAt<(Vec2, double)>(4).Item1));
        });
        var service = new SectionControlService(Substitute.For<IToolPositionService>(), map, _store) { TickHz = 10 };
        var fence = new BoundaryPolygon();
        foreach (var (e, n) in new[] { (-50.0, 0.0), (50.0, 0.0), (50.0, 100.0), (-50.0, 100.0) }) fence.Points.Add(new BoundaryPoint(e, n, 0));
        fence.UpdateBounds();
        service.SetFieldContext(new SectionFieldContext(new Boundary { OuterBoundary = fence }, null, true, false));
        service.SetAllAuto();
        return service;
    }

    // Where the tank opens and closes on one pass at 2 m/s.
    private (double On, double Off) Pass(SectionControlService service, double secondsOn, double secondsOff, double speed = 2)
    {
        double on = double.NaN, off = double.NaN;
        for (double n = -5; n < 110; n += 0.1)
        {
            service.Update(new Vec3(0, n, 0), 0, 0, speed);
            bool now = service.IsAnyRowNeeded(secondsOn, secondsOff);
            if (now && double.IsNaN(on)) on = n;
            if (!now && !double.IsNaN(on) && double.IsNaN(off)) off = n;
        }
        return (on, off);
    }

    [TestCase(3, 2)]
    [TestCase(1, 3)]
    public void Closes_its_own_time_ahead_of_the_edge(double secondsOn, double secondsOff)
    {
        var (on, off) = Pass(Field(), secondsOn, secondsOff);
        Assert.That(on, Is.EqualTo(0).Within(0.3), "as the rows, not before they are in the field");
        Assert.That(off, Is.EqualTo(100 - 2 * secondsOff).Within(0.6));
    }

    [Test]
    public void Runs_as_long_as_one_row_works()
    {
        var service = Field();
        _worked.UnionWith(new[] { 0, 2 });
        Assert.That(Pass(service, 1, 1).Off, Is.EqualTo(98).Within(0.6), "the middle row goes on");
        _worked.Add(1);
        Assert.That(Pass(service, 1, 1).Off, Is.EqualTo(38).Within(0.6), "all of them closed on worked ground");
        Assert.That(Pass(service, 1, 1, speed: 0.1).On, Is.NaN, "too slow");
        service.SetAllSections(SectionButtonState.Off);
        Assert.That(Pass(service, 1, 1).On, Is.NaN);
        service.SetSectionState(1, SectionButtonState.On);
        Assert.That(service.IsAnyRowNeeded(1, 1), Is.True, "a row on by hand");
    }

    // ---- Its messages ----

    [Test]
    public void Tells_the_task_controller_and_hears_the_tank()
    {
        var udp = Substitute.For<IUdpCommunicationService>();
        var sent = new List<byte[]>();
        udp.When(u => u.SendToModules(Arg.Any<byte[]>())).Do(c => sent.Add(c.Arg<byte[]>()));
        var tc = Substitute.For<IIsobusTaskControllerService>();
        var sections = Substitute.For<ISectionControlService>();
        var store = new ConfigurationStore { NumSections = 8 };
        using var tank = new AssociatedToolService(udp, sections, tc, store, () => _now);
        void Ticks(int n, bool field) { for (int i = 0; i < n; i++) { _now += 10; tank.Tick(field); } }

        Ticks(100, true);
        Assert.That(sent, Is.Empty, "no tank");
        store.Tool.AssociatedCommand = ToolConfig.IsobusTank;
        Ticks(200, false);
        Assert.That(sent, Has.Count.InRange(3, 5), "twice a second without a field");
        Assert.That(sent[0], Is.EqualTo(new byte[] { 0x80, 0x81, 0x7F, 0xE1, 1, 1, 0x62 }));

        // The planter works: the tank is on at once, and off at once when the field closes.
        tc.Status.Returns(new IsobusStatus(true, true, 8, 2, 0xFF));
        sections.IsAnyRowNeeded(default, default).ReturnsForAnyArgs(true);
        sent.Clear();
        Ticks(6, true);
        Assert.That((sent[^1][5], tank.IsOn), Is.EqualTo(((byte)3, true)));
        Ticks(1, false);
        Assert.That(sent[^1][5], Is.EqualTo(1));

        // Only the tank itself is heard: not a planter.
        Ticks(200, true);
        tc.Status.Returns(new IsobusStatus(true, true, 1, 1, 1));
        Ticks(200, true);
        Assert.That(tank.IsOn, Is.False);
        Assert.That(tank.StateJson(), Does.Contain("\"why\":\"PlanterGone\"").And.Contain("\"answered\":false"));
        udp.DataReceived += Raise.EventWith(new UdpDataReceivedEventArgs { PGN = 0xE1, Data = new byte[] { 0x80, 0x81, 0x80, 0xE1, 1, 7, 0 } });
        Assert.That(tank.StateJson(), Does.Contain("\"connected\":true,\"auto\":true,\"working\":true"));

        // The tool has one section itself: it would be taken for the tank.
        store.NumSections = 1; sent.Clear();
        Ticks(100, false);
        Assert.That(sent, Is.Empty);
        Assert.That(tank.ForRateController(new byte[] { 0x80, 0x81, 0x7F, 0xE5, 10, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }), Is.Null);
        store.Tool.AssociatedCommand = ToolConfig.RateControllerTank;
        Assert.That((tank.IsOwnSwitch(new byte[14]), tank.IsOwnSwitch(new byte[] { 0x80, 0x81, 0x7F })), Is.EqualTo((true, false)));
    }
}
