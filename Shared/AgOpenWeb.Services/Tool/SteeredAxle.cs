// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;

namespace AgOpenWeb.Services.Tool
{
    /// <summary>
    /// Where the axle of a towed implement is when it steers itself into the track of the tractor's rear axle. The axle
    /// stays at its distance from the hitch; its wheels turn towards the track, up to the angle they can take, and roll
    /// where they point. With an angle of 0 it is an ordinary fixed axle.
    /// </summary>
    public sealed class SteeredAxle
    {
        private struct Point { public double E, N; }

        private const double Spacing = 0.1, Jump = 5;
        //where the tractor's rear axle went, the oldest first
        private readonly List<Point> _track = new List<Point>();

        /// <summary>Radians; how far the wheels are turned now, + to the right.</summary>
        public double Angle { get; private set; }

        public bool IsFollowing => _track.Count > 0;

        /// <summary>After driving backwards or a jump: the track begins anew, straight ahead of the implement.</summary>
        public void Reset() { _track.Clear(); Angle = 0; }

        /// <param name="hitchE">East and north of the hitch now, and of the tractor's rear axle.</param>
        /// <param name="length">m from the hitch to the implement's axle.</param>
        /// <param name="most">Radians; the most its wheels turn to either side.</param>
        /// <param name="axleE">The implement's axle: before the step, and after it.</param>
        /// <returns>False when it can't be told: treat it as a fixed axle for this step.</returns>
        public bool Follow(double hitchE, double hitchN, double tractorE, double tractorN, double length, double most, ref double axleE, ref double axleN)
        {
            if (length < 0.5) return false;
            var tractor = new Point { E = tractorE, N = tractorN };
            if (_track.Count > 0 && Distance(_track[_track.Count - 1], tractor) > Jump) Reset();
            if (_track.Count == 0)
            {
                double way = Distance(new Point { E = axleE, N = axleN }, tractor);
                if (way > length + 2 * Jump) return false;
                int n = Math.Max(1, (int)(way / Spacing));
                //a little beyond the axle, so that the first target is found
                for (int i = -5; i <= n; i++) _track.Add(new Point { E = axleE + (tractorE - axleE) * i / n, N = axleN + (tractorN - axleN) * i / n });
            }
            else if (Distance(_track[_track.Count - 1], tractor) >= Spacing) _track.Add(tractor);

            //the place on the track that is as far from the hitch as the axle
            var hitch = new Point { E = hitchE, N = hitchN };
            Point near = tractor, target = tractor;
            int found = -1;
            for (int i = _track.Count - 1; i >= 0; i--)
            {
                double far = Distance(hitch, _track[i]);
                if (far >= length)
                {
                    double before = Distance(hitch, near), part = far - before < 1e-9 ? 1 : (length - before) / (far - before);
                    target = new Point { E = near.E + (_track[i].E - near.E) * part, N = near.N + (_track[i].N - near.N) * part };
                    found = i;
                    break;
                }
                near = _track[i];
            }
            if (found < 0) return false;
            if (found > 100) _track.RemoveRange(0, found - 50);

            double heading = Math.Atan2(hitchE - axleE, hitchN - axleN);
            double toE = target.E - axleE, toN = target.N - axleN, angle = Math.Sqrt(toE * toE + toN * toN) < 1e-6 ? 0 : Turn(Math.Atan2(toE, toN) - heading);
            if (Math.Abs(angle) <= most) { Angle = angle; axleE = target.E; axleN = target.N; }
            else
            {
                //the wheels are at their stop: they roll that way until the axle has its distance again
                Angle = angle > 0 ? most : -most;
                double wayE = Math.Sin(heading + Angle), wayN = Math.Cos(heading + Angle), dE = hitchE - axleE, dN = hitchN - axleN;
                double along = dE * wayE + dN * wayN, root = along * along - (dE * dE + dN * dN - length * length);
                if (root < 0) return false;
                double step = along - Math.Sqrt(root);
                axleE += step * wayE; axleN += step * wayN;
            }
            //exactly its distance from the hitch
            double e = axleE - hitchE, nn = axleN - hitchN, r = Math.Sqrt(e * e + nn * nn);
            if (r < 0.1) return false;
            axleE = hitchE + e / r * length; axleN = hitchN + nn / r * length;
            return true;
        }

        private static double Turn(double a) { while (a > Math.PI) a -= 2 * Math.PI; while (a < -Math.PI) a += 2 * Math.PI; return a; }
        private static double Distance(Point a, Point b) => Math.Sqrt((a.E - b.E) * (a.E - b.E) + (a.N - b.N) * (a.N - b.N));
    }
}
