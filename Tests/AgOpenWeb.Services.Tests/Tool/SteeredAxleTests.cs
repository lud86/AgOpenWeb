// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.Tool;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.Tool
{
    [TestFixture]
    public class SteeredAxleTests
    {
        private const double Hitch = 1, Length = 5.15;

        // The tractor goes 20 m straight north, then round a circle to the right of 12 m, then straight on. The most the
        // implement's axle is off the track of the tractor's in the circle, + to the inside, and at the very end.
        private static (double Circle, double End, double Angle) Drive(double degrees, double noise = 0)
        {
            const double radius = 12, step = 0.4;
            var axle = new SteeredAxle();
            var random = new Random(1);
            double e = 0, n = 0, h = 0, axleE = 0, axleN = -Hitch - Length, circle = 0, most = 0, exitE = 0, exitN = 0, entry = -1;
            for (double s = 0; s < 20 + radius * Math.PI * 1.5 + 40; s += step)
            {
                bool round = s > 20 && s < 20 + radius * Math.PI * 1.5;
                if (round && entry < 0) entry = n;
                e += Math.Sin(h + (round ? step / radius / 2 : 0)) * step; n += Math.Cos(h + (round ? step / radius / 2 : 0)) * step;
                if (round) { h += step / radius; exitE = e; exitN = n; }
                double je = e + (random.NextDouble() - 0.5) * noise, jn = n + (random.NextDouble() - 0.5) * noise;
                Assert.That(axle.Follow(je - Math.Sin(h) * Hitch, jn - Math.Cos(h) * Hitch, je, jn, Length, degrees * Math.PI / 180, ref axleE, ref axleN), Is.True);
                if (s > 45 && round) { double r = Math.Sqrt((axleE - radius) * (axleE - radius) + (axleN - entry) * (axleN - entry)); circle = radius - r; }
                most = Math.Max(most, Math.Abs(axle.Angle));
            }
            // off the last straight line
            double end = (axleE - exitE) * Math.Cos(h) - (axleN - exitN) * Math.Sin(h);
            return (circle, end, most * 180 / Math.PI);
        }

        [Test]
        public void Without_a_stop_it_runs_in_the_tractors_track()
        {
            var d = Drive(60);
            Assert.That(d.Circle, Is.EqualTo(0).Within(0.15));
            Assert.That(d.End, Is.EqualTo(0).Within(0.03));
        }

        [Test]
        public void A_fixed_axle_cuts_the_corner()
        {
            // The radius of an ordinary towed axle: r² = 12² + 1² - 5.15²
            Assert.That(Drive(0).Circle, Is.EqualTo(12 - Math.Sqrt(144 + 1 - Length * Length)).Within(0.2));
        }

        [Test]
        public void The_most_it_turns_lies_between_the_two()
        {
            var some = Drive(5);
            Assert.That(some.Angle, Is.EqualTo(5).Within(0.01));
            Assert.That(some.Circle, Is.InRange(0.3, 0.9));
            Assert.That(Drive(10).Circle, Is.LessThan(some.Circle));
            Assert.That(some.End, Is.EqualTo(0).Within(0.05), "back in the track after the bend");
        }

        [Test]
        public void A_shaking_position_does_not_throw_it_off()
        {
            var d = Drive(25, 0.04);
            Assert.That(d.Circle, Is.EqualTo(0).Within(0.2));
            Assert.That(d.End, Is.EqualTo(0).Within(0.08));
        }

        [Test]
        public void It_starts_again_after_a_jump()
        {
            var axle = new SteeredAxle();
            double e = 0, n = -6.15;
            Assert.That(axle.Follow(0, -1, 0, 0, Length, 0.4, ref e, ref n), Is.True);
            e = 500; n = -6.15;
            Assert.That(axle.Follow(500, -1, 500, 0, Length, 0.4, ref e, ref n), Is.True);
            Assert.That(new[] { e, n }, Is.EqualTo(new[] { 500, -6.15 }).Within(0.01));
        }

        // The same through the app's own tool position, at 100 Hz: 20 m straight, then a circle to the right of 12 m.
        private static double Inside(bool steered, double back = 0)
        {
            var config = new ConfigurationStore();
            config.Vehicle.HitchLength = Hitch;
            config.Tool.SetToolType("trailing"); config.Tool.TrailingHitchLength = Length; config.Tool.TrailingToolToPivotLength = 0;
            config.Tool.IsSteeredAxle = steered; config.Tool.SteeredAxleAngle = 40;
            var service = new ToolPositionService(config);
            const double radius = 12, step = 0.03;
            double e = 0, n = 0, h = 0;
            for (int i = 0; i < 60; i++) service.Update(new Vec3(e, n, h), h);
            for (double s = 0; s < 20; s += step) { n += step; service.Update(new Vec3(e, n, h), h); }
            double entry = n;
            for (double s = 0; s < radius * Math.PI * 1.5; s += step)
            {
                h += step / radius; e += Math.Sin(h) * step; n += Math.Cos(h) * step;
                service.Update(new Vec3(e, n, h), h);
            }
            for (double s = 0; s < back; s += step) { e -= Math.Sin(h) * step; n -= Math.Cos(h) * step; service.Update(new Vec3(e, n, h), h); }
            var at = service.ToolPivotPosition;
            return radius - Math.Sqrt((at.Easting - radius) * (at.Easting - radius) + (at.Northing - entry) * (at.Northing - entry));
        }

        [Test]
        public void The_tool_follows_it_only_when_it_is_set()
        {
            Assert.That(Inside(true), Is.EqualTo(0).Within(0.2));
            Assert.That(Inside(false), Is.GreaterThan(0.8));
            Assert.That(double.IsFinite(Inside(true, 3)), Is.True, "backwards");
        }
    }
}
