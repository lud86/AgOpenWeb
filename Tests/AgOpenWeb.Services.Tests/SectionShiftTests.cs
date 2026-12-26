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
    public void TearDown() { SectionShift.Set(null); SectionShift.SetEdges(null); }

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
}
