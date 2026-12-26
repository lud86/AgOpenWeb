// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace AgOpenWeb.Services.RateMap;

/// <summary>A map file that can't be used, with the code the page shows a text for.</summary>
public sealed class RateMapException : Exception
{
    public string Code { get; }
    public RateMapException(string code) : base(code) => Code = code;
}

/// <summary>
/// A shapefile's coordinates to WGS84, from its .prj: geographic, Lambert conformal conic (Lambert-93, the
/// CC zones), transverse Mercator (UTM) and web Mercator, on WGS84 or a datum that is the same to well under a
/// metre here (RGF93, ETRS89). Any other is refused, never guessed: a map in the wrong place is a wrong dose.
/// </summary>
public sealed class MapProjection
{
    private const double Deg = Math.PI / 180;
    private readonly Func<double, double, (double Lat, double Lon)> _inverse;
    private MapProjection(Func<double, double, (double, double)> inverse) => _inverse = inverse;

    public (double Lat, double Lon) ToWgs84(double x, double y)
    {
        var (lat, lon) = _inverse(x, y);
        if (!double.IsFinite(lat) || !double.IsFinite(lon) || Math.Abs(lat) > 90 || Math.Abs(lon) > 180)
            throw new RateMapException("coordinates");
        return (lat, lon);
    }

    public static readonly MapProjection Geographic = new((x, y) => (y, x));

    public static readonly MapProjection Lambert93 =
        Conic(6378137, 298.257222101, 46.5, 3, 44, 49, 1, 700000, 6600000);

    /// <summary>With no .prj: degrees, or Lambert-93 when the coordinates can be nothing else in France.</summary>
    public static MapProjection FromBounds(double minX, double minY, double maxX, double maxY)
    {
        if (minX >= -180 && maxX <= 180 && minY >= -90 && maxY <= 90) return Geographic;
        if (minX > 50_000 && maxX < 1_300_000 && minY > 6_000_000 && maxY < 7_200_000) return Lambert93;
        throw new RateMapException("projection");
    }

    public static MapProjection FromPrj(string wkt)
    {
        var flat = Regex.Replace(wkt, @"[\s_]", "").ToUpperInvariant();
        // The datum's own name: TOWGS84 also stands in the .prj of datums that are far off (NTF, ED50).
        var datum = Regex.Match(flat, "DATUM\\[\"([^\"]+)\"");
        if (!datum.Success || !Regex.IsMatch(datum.Groups[1].Value, "WGS(19)?84|WORLDGEODETICSYSTEM(19)?84|RGF(19)?93|RESEAUGEODESIQUEFRANCAIS(19)?93|ETRS(19)?89|EUROPEANTERRESTRIALREFERENCESYSTEM(19)?89"))
            throw new RateMapException("projection");
        var name = Regex.Match(wkt, "PROJECTION\\s*\\[\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase);
        if (!name.Success)
        {
            if (flat.Contains("PROJCS[")) throw new RateMapException("projection");
            return Geographic;
        }
        // Metres only: the last UNIT is the projected one.
        var units = Regex.Matches(wkt, "UNIT\\s*\\[\\s*\"[^\"]*\"\\s*,\\s*([0-9.eE+-]+)", RegexOptions.IgnoreCase);
        if (units.Count == 0 || Math.Abs(Num(units[^1].Groups[1].Value) - 1) > 1e-9) throw new RateMapException("projection");
        var ell = Regex.Match(wkt, "SPHEROID\\s*\\[\\s*\"[^\"]*\"\\s*,\\s*([0-9.eE+]+)\\s*,\\s*([0-9.eE+]+)", RegexOptions.IgnoreCase);
        double a = ell.Success ? Num(ell.Groups[1].Value) : 6378137, rf = ell.Success ? Num(ell.Groups[2].Value) : 298.257223563;

        double? P(string key)
        {
            var m = Regex.Match(wkt, "PARAMETER\\s*\\[\\s*\"" + key + "\"\\s*,\\s*([0-9.eE+-]+)", RegexOptions.IgnoreCase);
            return m.Success ? Num(m.Groups[1].Value) : null;
        }
        double fe = P("false_easting") ?? 0, fn = P("false_northing") ?? 0;
        double lon0 = P("central_meridian") ?? P("longitude_of_origin") ?? P("longitude_of_center") ?? throw new RateMapException("projection");
        double lat0 = P("latitude_of_origin") ?? P("latitude_of_center") ?? 0, k = P("scale_factor") ?? 1;
        var kind = name.Groups[1].Value.Replace("_", "").ToUpperInvariant();
        if (kind.StartsWith("LAMBERTCONFORMALCONIC", StringComparison.Ordinal))
        {
            double p1 = P("standard_parallel_1") ?? lat0;
            return Conic(a, rf, lat0, lon0, p1, P("standard_parallel_2") ?? p1, k, fe, fn);
        }
        if (kind is "TRANSVERSEMERCATOR" or "GAUSSKRUGER") return Transverse(a, rf, lat0, lon0, k, fe, fn);
        if (kind is "MERCATORAUXILIARYSPHERE" || (kind.StartsWith("MERCATOR", StringComparison.Ordinal) && flat.Contains("PSEUDO")))
            return new((x, y) => ((2 * Math.Atan(Math.Exp((y - fn) / a)) - Math.PI / 2) / Deg, lon0 + (x - fe) / a / Deg));
        throw new RateMapException("projection");
    }

    private static double Num(string s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : throw new RateMapException("projection");

    // Snyder, Map Projections (USGS 1395), 15-1 to 15-11.
    private static MapProjection Conic(double a, double rf, double lat0, double lon0, double p1, double p2, double k, double fe, double fn)
    {
        double e2 = 2 / rf - 1 / (rf * rf), e = Math.Sqrt(e2);
        double M(double p) => Math.Cos(p) / Math.Sqrt(1 - e2 * Math.Sin(p) * Math.Sin(p));
        double T(double p) => Math.Tan(Math.PI / 4 - p / 2) / Math.Pow((1 - e * Math.Sin(p)) / (1 + e * Math.Sin(p)), e / 2);
        double r1 = p1 * Deg, r2 = p2 * Deg;
        double n = Math.Abs(r1 - r2) < 1e-10 ? Math.Sin(r1) : Math.Log(M(r1) / M(r2)) / Math.Log(T(r1) / T(r2));
        double f = M(r1) / (n * Math.Pow(T(r1), n)), rho0 = a * k * f * Math.Pow(T(lat0 * Deg), n);
        return new((x, y) =>
        {
            double dx = x - fe, dy = rho0 - (y - fn), s = Math.Sign(n);
            double rho = s * Math.Sqrt(dx * dx + dy * dy), t = Math.Pow(rho / (a * k * f), 1 / n);
            double p = Math.PI / 2 - 2 * Math.Atan(t);
            for (int i = 0; i < 12; i++)
                p = Math.PI / 2 - 2 * Math.Atan(t * Math.Pow((1 - e * Math.Sin(p)) / (1 + e * Math.Sin(p)), e / 2));
            return (p / Deg, lon0 + Math.Atan2(s * dx, s * dy) / n / Deg);
        });
    }

    // Snyder 8-17 to 8-25.
    private static MapProjection Transverse(double a, double rf, double lat0, double lon0, double k, double fe, double fn)
    {
        double e2 = 2 / rf - 1 / (rf * rf), ep2 = e2 / (1 - e2);
        double Arc(double p) => a * ((1 - e2 / 4 - 3 * e2 * e2 / 64 - 5 * e2 * e2 * e2 / 256) * p
            - (3 * e2 / 8 + 3 * e2 * e2 / 32 + 45 * e2 * e2 * e2 / 1024) * Math.Sin(2 * p)
            + (15 * e2 * e2 / 256 + 45 * e2 * e2 * e2 / 1024) * Math.Sin(4 * p) - 35 * e2 * e2 * e2 / 3072 * Math.Sin(6 * p));
        double m0 = Arc(lat0 * Deg), e1 = (1 - Math.Sqrt(1 - e2)) / (1 + Math.Sqrt(1 - e2));
        return new((x, y) =>
        {
            double mu = (m0 + (y - fn) / k) / (a * (1 - e2 / 4 - 3 * e2 * e2 / 64 - 5 * e2 * e2 * e2 / 256));
            double p = mu + (3 * e1 / 2 - 27 * Math.Pow(e1, 3) / 32) * Math.Sin(2 * mu) + (21 * e1 * e1 / 16 - 55 * Math.Pow(e1, 4) / 32) * Math.Sin(4 * mu)
                + 151 * Math.Pow(e1, 3) / 96 * Math.Sin(6 * mu) + 1097 * Math.Pow(e1, 4) / 512 * Math.Sin(8 * mu);
            double sin = Math.Sin(p), cos = Math.Cos(p), t = Math.Tan(p) * Math.Tan(p), c = ep2 * cos * cos, w = 1 - e2 * sin * sin;
            double nu = a / Math.Sqrt(w), r = a * (1 - e2) / Math.Pow(w, 1.5), d = (x - fe) / (nu * k);
            double lat = p - nu * Math.Tan(p) / r * (d * d / 2 - (5 + 3 * t + 10 * c - 4 * c * c - 9 * ep2) * Math.Pow(d, 4) / 24
                + (61 + 90 * t + 298 * c + 45 * t * t - 252 * ep2 - 3 * c * c) * Math.Pow(d, 6) / 720);
            double lon = (d - (1 + 2 * t + c) * Math.Pow(d, 3) / 6 + (5 - 2 * c + 28 * t - 3 * c * c + 8 * ep2 + 24 * t * t) * Math.Pow(d, 5) / 120) / cos;
            return (lat / Deg, lon0 + lon / Deg);
        });
    }
}
