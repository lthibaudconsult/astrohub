// Licensed under the Mozilla Public License 2.0.
// Low-precision astronomy (Meeus, "Astronomical Algorithms"): good to ~1 arcmin for pointing
// and ~1 min for rise/set/twilight, which is what planning needs. The client has a JS twin.
namespace AstroHub.Astronomy;

public sealed record Observer(double LatitudeDeg, double LongitudeDeg, double ElevationM = 0, string Name = "");

public sealed record HorizontalCoordinates(double AltitudeDeg, double AzimuthDeg);

public sealed record NightInfo(DateTimeOffset? Sunset, DateTimeOffset? AstroDusk, DateTimeOffset? AstroDawn, DateTimeOffset? Sunrise);

public sealed record Visibility(DateTimeOffset? Rise, DateTimeOffset? Transit, DateTimeOffset? Set, double MaxAltitudeDeg, bool AlwaysUp, bool NeverUp);

public static class Astro
{
    private const double D2R = Math.PI / 180, R2D = 180 / Math.PI;

    /// <summary>Formats a right ascension given in DEGREES as "HHhMMmSSs".</summary>
    public static string FmtRa(double raDegrees)
    {
        var h = ((raDegrees / 15 % 24) + 24) % 24;
        int hh = (int)h, mm = (int)((h - hh) * 60);
        double ss = ((h - hh) * 60 - mm) * 60;
        return $"{hh:00}h{mm:00}m{ss:00}s";
    }

    /// <summary>Formats a declination in degrees as "+DD°MM'SS\"".</summary>
    public static string FmtDec(double decDegrees)
    {
        var sign = decDegrees < 0 ? '-' : '+';
        var a = Math.Abs(decDegrees);
        int dd = (int)a, mm = (int)((a - dd) * 60);
        double ss = ((a - dd) * 60 - mm) * 60;
        return $"{sign}{dd:00}°{mm:00}'{ss:00}\"";
    }

    public static double JulianDate(DateTimeOffset t) => t.UtcDateTime.ToOADate() + 2415018.5;

    /// <summary>Greenwich mean sidereal time, degrees.</summary>
    public static double Gmst(double jd)
    {
        var T = (jd - 2451545.0) / 36525.0;
        var g = 280.46061837 + 360.98564736629 * (jd - 2451545.0) + 0.000387933 * T * T - T * T * T / 38710000.0;
        return Norm360(g);
    }

    public static double LocalSiderealDeg(DateTimeOffset t, double lonDeg) => Norm360(Gmst(JulianDate(t)) + lonDeg);

    /// <summary>Precesses J2000 RA/Dec (degrees) to the mean equinox of date (IAU 1976).</summary>
    public static (double RaDeg, double DecDeg) PrecessFromJ2000(double raDeg, double decDeg, DateTimeOffset date)
    {
        var T = (JulianDate(date) - 2451545.0) / 36525.0;
        var zeta = (2306.2181 * T + 0.30188 * T * T + 0.017998 * T * T * T) / 3600 * D2R;
        var z = (2306.2181 * T + 1.09468 * T * T + 0.018203 * T * T * T) / 3600 * D2R;
        var theta = (2004.3109 * T - 0.42665 * T * T - 0.041833 * T * T * T) / 3600 * D2R;
        double ra = raDeg * D2R, dec = decDeg * D2R;
        var A = Math.Cos(dec) * Math.Sin(ra + zeta);
        var B = Math.Cos(theta) * Math.Cos(dec) * Math.Cos(ra + zeta) - Math.Sin(theta) * Math.Sin(dec);
        var C = Math.Sin(theta) * Math.Cos(dec) * Math.Cos(ra + zeta) + Math.Cos(theta) * Math.Sin(dec);
        var newRa = Math.Atan2(A, B) + z;
        var newDec = Math.Asin(Math.Clamp(C, -1, 1));
        return (Norm360(newRa * R2D), newDec * R2D);
    }

    /// <summary>Inverse of <see cref="PrecessFromJ2000"/> (iterative, sub-arcsecond).</summary>
    public static (double RaDeg, double DecDeg) PrecessToJ2000(double raDeg, double decDeg, DateTimeOffset date)
    {
        double ra = raDeg, dec = decDeg;
        for (var i = 0; i < 4; i++)
        {
            var (pr, pd) = PrecessFromJ2000(ra, dec, date);
            ra = Norm360(ra - Wrap180(pr - raDeg)); dec -= pd - decDeg;
        }
        return (ra, dec);
    }

    public static HorizontalCoordinates ToHorizontal(double raDeg, double decDeg, Observer obs, DateTimeOffset t)
    {
        var ha = (LocalSiderealDeg(t, obs.LongitudeDeg) - raDeg) * D2R;
        double lat = obs.LatitudeDeg * D2R, dec = decDeg * D2R;
        var sinAlt = Math.Sin(dec) * Math.Sin(lat) + Math.Cos(dec) * Math.Cos(lat) * Math.Cos(ha);
        var alt = Math.Asin(Math.Clamp(sinAlt, -1, 1));
        var az = Math.Atan2(-Math.Sin(ha) * Math.Cos(dec), Math.Sin(dec) * Math.Cos(lat) - Math.Cos(dec) * Math.Sin(lat) * Math.Cos(ha));
        return new HorizontalCoordinates(alt * R2D, Norm360(az * R2D));
    }

    /// <summary>Apparent Sun RA/Dec, degrees (~0.01°).</summary>
    public static (double RaDeg, double DecDeg) Sun(DateTimeOffset t)
    {
        var n = JulianDate(t) - 2451545.0;
        var L = Norm360(280.460 + 0.9856474 * n);
        var g = Norm360(357.528 + 0.9856003 * n) * D2R;
        var lambda = (L + 1.915 * Math.Sin(g) + 0.020 * Math.Sin(2 * g)) * D2R;
        var eps = (23.439 - 0.0000004 * n) * D2R;
        var ra = Math.Atan2(Math.Cos(eps) * Math.Sin(lambda), Math.Cos(lambda));
        var dec = Math.Asin(Math.Sin(eps) * Math.Sin(lambda));
        return (Norm360(ra * R2D), dec * R2D);
    }

    public static double SunAltitude(Observer obs, DateTimeOffset t)
    {
        var (ra, dec) = Sun(t);
        return ToHorizontal(ra, dec, obs, t).AltitudeDeg;
    }

    /// <summary>The night that starts on the evening of <paramref name="localDate"/> (sunset → next sunrise).</summary>
    public static NightInfo Night(Observer obs, DateTimeOffset localNoon)
    {
        DateTimeOffset? sunset = null, dusk = null, dawn = null, sunrise = null;
        var step = TimeSpan.FromMinutes(2);
        var prev = SunAltitude(obs, localNoon);
        for (var t = localNoon + step; t <= localNoon.AddHours(24); t += step)
        {
            var alt = SunAltitude(obs, t);
            DateTimeOffset Cross(double level) => t - step * ((alt - level) / (alt - prev));
            if (prev >= -0.833 && alt < -0.833 && sunset == null) sunset = Cross(-0.833);
            if (prev >= -18 && alt < -18 && dusk == null) dusk = Cross(-18);
            if (prev < -18 && alt >= -18 && dusk != null && dawn == null) dawn = Cross(-18);
            if (prev < -0.833 && alt >= -0.833 && sunset != null && sunrise == null) sunrise = Cross(-0.833);
            prev = alt;
        }
        return new NightInfo(sunset, dusk, dawn, sunrise);
    }

    /// <summary>Rise/transit/set of a J2000 object above <paramref name="minAltDeg"/> between two instants.</summary>
    public static Visibility Visibility(double raJ2000Deg, double decJ2000Deg, Observer obs, DateTimeOffset from, DateTimeOffset to, double minAltDeg = 0)
    {
        var (ra, dec) = PrecessFromJ2000(raJ2000Deg, decJ2000Deg, from);
        var step = TimeSpan.FromMinutes(5);
        DateTimeOffset? rise = null, set = null, transit = null;
        double max = double.MinValue, prev = ToHorizontal(ra, dec, obs, from).AltitudeDeg;
        var anyUp = prev >= minAltDeg; var allUp = anyUp;
        if (prev > max) { max = prev; transit = from; }
        for (var t = from + step; t <= to; t += step)
        {
            var alt = ToHorizontal(ra, dec, obs, t).AltitudeDeg;
            if (alt > max) { max = alt; transit = t; }
            if (prev < minAltDeg && alt >= minAltDeg && rise == null) rise = t - step * ((alt - minAltDeg) / (alt - prev));
            if (prev >= minAltDeg && alt < minAltDeg) set = t - step * ((alt - minAltDeg) / (alt - prev));
            anyUp |= alt >= minAltDeg; allUp &= alt >= minAltDeg;
            prev = alt;
        }
        return new Visibility(rise, transit, set, max, allUp, !anyUp);
    }

    public static double Norm360(double d) { d %= 360; return d < 0 ? d + 360 : d; }
    public static double Wrap180(double d) { d = Norm360(d); return d > 180 ? d - 360 : d; }
}
