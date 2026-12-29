// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Coverage;
using AgOpenWeb.Models.Sections;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Section;
using NSubstitute;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests;

/// <summary>A spreader's curved pattern (lud86 fork): each section switches and paints where its fertiliser lands.</summary>
[TestFixture]
[NonParallelizable]
public class SectionShiftTests
{
    [TearDown]
    public void TearDown() { SectionShift.Set(null); SectionShift.SetEdges(null); SectionShift.SetTimes(null); }

    [Test]
    public void Each_section_opens_when_its_own_strip_enters_the_field()
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        var config = ConfigurationStore.Instance;
        config.NumSections = 2;
        config.Tool.SetSectionWidth(0, 400); config.Tool.SetSectionWidth(1, 400);
        config.Tool.Offset = 0; config.Tool.LookAheadOnSetting = 0; config.Tool.LookAheadOffSetting = 0; config.Tool.TurnOffDelay = 0;
        config.Tool.SlowSpeedCutoff = 0; config.Tool.IsSectionOffWhenOut = true; config.Tool.IsHeadlandSectionControl = false;
        var coverage = Substitute.For<ICoverageMapService>();
        coverage.GetSegmentCoverageMulti(default, default, default, default, default)
            .ReturnsForAnyArgs(_ => (new CoverageResult(0, false, false, 0), new CoverageResult(0, false, false, 0), new CoverageResult(0, false, false, 0)));
        var service = new SectionControlService(Substitute.For<IToolPositionService>(), coverage, config) { TickHz = 10 };
        var fence = new BoundaryPolygon();
        foreach (var (e, n) in new[] { (-50.0, 0.0), (50.0, 0.0), (50.0, 100.0), (-50.0, 100.0) }) fence.Points.Add(new BoundaryPoint(e, n, 0));
        fence.UpdateBounds();
        service.SetFieldContext(new SectionFieldContext(new Boundary { OuterBoundary = fence }, null, true, false));
        service.SetAllAuto();
        service.MasterState = SectionMasterState.Auto;
        SectionShift.Set(new[] { -15.0, -21.0 });

        double[] on = { double.NaN, double.NaN }, off = { double.NaN, double.NaN };
        for (double n = -5; n < 130; n += 0.25)
        {
            service.Update(new Vec3(0, n, 0), 0, 0, 2.5);
            for (int i = 0; i < 2; i++)
            {
                bool now = service.SectionStates[i].IsOn;
                if (now && double.IsNaN(on[i])) on[i] = n;
                if (!now && !double.IsNaN(on[i]) && double.IsNaN(off[i])) off[i] = n;
            }
        }
        Assert.Multiple(() =>
        {
            Assert.That(on[0], Is.EqualTo(15).Within(0.6)); Assert.That(on[1], Is.EqualTo(21).Within(0.6));
            Assert.That(off[0], Is.EqualTo(115).Within(0.6)); Assert.That(off[1], Is.EqualTo(121).Within(0.6));
        });
        coverage.Received().StartMapping(1, Arg.Is<Vec2>(p => p.Northing < 1 && p.Northing > -1), Arg.Any<Vec2>(), Arg.Any<CoverageColor?>());

        // Along a border the left half works 1 m wider: painted there, then back to the tool's own.
        SectionShift.SetEdges(new[] { (-5.0, 0.0), (0.0, 4.0) });
        service.Update(new Vec3(0, 50, 0), 0, 0, 2.5);
        Assert.That((service.SectionStates[0].PositionLeft, service.SectionStates[1].PositionRight), Is.EqualTo((-5.0, 4.0)));
        SectionShift.SetEdges(null);
        service.Update(new Vec3(0, 51, 0), 0, 0, 2.5);
        Assert.That(service.SectionStates[0].PositionLeft, Is.EqualTo(-4.0));
    }

    // ---- A spreader's two lines, the implement's times, the outer sections' tolerance ----

    private SectionControlService Field(double coverage, out ICoverageMapService map, int sections = 2, double from = 0, double to = 100)
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        var config = ConfigurationStore.Instance;
        config.NumSections = sections;
        for (int i = 0; i < sections; i++) config.Tool.SetSectionWidth(i, 400);
        config.Tool.Offset = 0; config.Tool.LookAheadOnSetting = 0; config.Tool.LookAheadOffSetting = 0; config.Tool.TurnOffDelay = 0;
        config.Tool.SlowSpeedCutoff = 0; config.Tool.IsSectionOffWhenOut = true; config.Tool.IsHeadlandSectionControl = false;
        var covered = new CoverageResult(coverage, coverage > 0, coverage >= 1, 0);
        map = Substitute.For<ICoverageMapService>();
        map.GetSegmentCoverageMulti(default, default, default, default, default).ReturnsForAnyArgs(_ => (covered, covered, covered));
        var service = new SectionControlService(Substitute.For<IToolPositionService>(), map, config) { TickHz = 10 };
        var fence = new BoundaryPolygon();
        foreach (var (e, n) in new[] { (-50.0, from), (50.0, from), (50.0, to), (-50.0, to) }) fence.Points.Add(new BoundaryPoint(e, n, 0));
        fence.UpdateBounds();
        service.SetFieldContext(new SectionFieldContext(new Boundary { OuterBoundary = fence }, null, true, false));
        service.SetAllAuto();
        service.MasterState = SectionMasterState.Auto;
        return service;
    }

    private static (double On, double Off) Drive(SectionControlService service, double step = 0.25, double speed = 2.5, bool commanded = false)
    {
        double on = double.NaN, off = double.NaN;
        for (double n = -20; n < 170; n += step)
        {
            service.Update(new Vec3(0, n, 0), 0, 0, speed);
            bool now = commanded ? (service.GetSectionBits64() & 1) != 0 : service.SectionStates[0].IsOn;
            if (now && double.IsNaN(on)) on = n;
            if (!now && !double.IsNaN(on) && double.IsNaN(off)) off = n;
        }
        return (on, off);
    }

    [TestCase(39, -2)] // opens far behind, closes ahead of the discs
    [TestCase(30, 4)]
    [TestCase(8, 21)]  // the other way round
    public void A_spreader_opens_on_one_line_and_closes_on_the_other(double open, double close)
    {
        var service = Field(0, out var map);
        SectionShift.Set(new[] { -close, -close }, new[] { -open, -open });
        var (on, off) = Drive(service);
        Assert.That(on, Is.EqualTo(open).Within(0.6));
        Assert.That(off, Is.EqualTo(100 + close).Within(0.6));
        // painted from the line furthest behind
        map.Received().StartMapping(0, Arg.Is<Vec2>(p => System.Math.Abs(p.Northing - (open - System.Math.Max(open, close))) < 1), Arg.Any<Vec2>(), Arg.Any<CoverageColor?>());
    }

    [Test]
    public void A_field_shorter_than_the_distance_between_both_lines_is_not_opened_for_nothing()
    {
        var service = Field(0, out _, from: 0, to: 10);
        SectionShift.Set(new[] { -8.0, -8.0 }, new[] { -21.0, -21.0 });
        Assert.That(Drive(service).On, Is.NaN);
    }

    [Test]
    public void The_implements_times_take_the_place_of_the_look_ahead()
    {
        var service = Field(0, out _);
        SectionShift.SetTimes((1.0, 0.5));
        var asked = Drive(service, commanded: true);
        // 2.5 m/s: asked to close 1.25 m before the field's end; asked to open 2.5 m before it counts as open
        Assert.That(asked.Off, Is.EqualTo(98.75).Within(0.6));
        service = Field(0, out _);
        Assert.That(Drive(service).On - asked.On, Is.EqualTo(2.5).Within(0.6));
    }

    [Test]
    public void The_outer_sections_may_stick_out_by_the_tolerance_and_no_more()
    {
        bool On(double east, double cm)
        {
            var service = Field(0, out _);
            ConfigurationStore.Instance.Tool.BoundaryTolerance = cm;
            for (int i = 0; i < 5; i++) service.Update(new Vec3(east, 50, 0), 0, 0, 2.5);
            Assert.That(service.SectionStates[0].IsOn, Is.True, "the section inside");
            return service.SectionStates[1].IsOn;
        }
        Assert.Multiple(() =>
        {
            Assert.That(On(46.5, 0), Is.False); // 50 cm out
            Assert.That(On(46.5, 60), Is.True);
            Assert.That(On(47, 60), Is.False);
        });
    }

    [Test]
    public void The_outer_sections_open_only_for_more_than_the_tolerance()
    {
        bool[] On(double cm)
        {
            var service = Field(0.9, out _, 3); // 40 cm of 4 m left to work
            ConfigurationStore.Instance.Tool.OverlapTolerance = cm;
            for (int i = 0; i < 5; i++) service.Update(new Vec3(0, 50, 0), 0, 0, 2.5);
            return new[] { service.SectionStates[0].IsOn, service.SectionStates[1].IsOn, service.SectionStates[2].IsOn };
        }
        Assert.That(On(0), Is.EqualTo(new[] { true, true, true }));
        Assert.That(On(50), Is.EqualTo(new[] { false, true, false }));
    }

    [TestCase(100, true)]
    [TestCase(85, false)]
    public void The_coverage_to_close_is_the_operators(int close, bool stays)
    {
        var service = Field(0, out var map);
        ConfigurationStore.Instance.Tool.MinCoverage = 70; ConfigurationStore.Instance.Tool.CloseCoverage = close;
        for (int i = 0; i < 5; i++) service.Update(new Vec3(0, 50, 0), 0, 0, 2.5);
        var most = new CoverageResult(0.9, true, false, 0);
        map.GetSegmentCoverageMulti(default, default, default, default, default).ReturnsForAnyArgs(_ => (most, most, most));
        for (int i = 0; i < 5; i++) service.Update(new Vec3(0, 51, 0), 0, 0, 2.5);
        Assert.That(service.SectionStates[0].IsOn, Is.EqualTo(stays));
    }
}
