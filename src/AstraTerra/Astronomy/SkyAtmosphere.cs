namespace AstraTerra.Astronomy;

/// <summary>What the air does to one body: a colour filter and an opacity, 1 for no change.</summary>
public readonly record struct AtmosphereLook(float Red, float Green, float Blue, float Opacity)
{
    public static AtmosphereLook None { get; } = new(1f, 1f, 1f, 1f);
}

/// <summary>
/// The air between the observer and a body in the sky: extinction that dims and reddens a low body,
/// a daylight veil that thickens towards the horizon, the weather, and the small image motion of
/// the seeing.
/// </summary>
/// <remarks>
/// <para>
/// The near-body shader (<c>astranearbody.fsh</c>) runs the same extinction and veil per pixel, so
/// a giant tens of degrees across reddens along its lower limb only. The numbers here and there
/// must stay the same.
/// </para>
/// <para>
/// Extinction is counted from the zenith: a body overhead keeps its colour, so the pictures and the
/// brightness model keep the look they were tuned to, and only the extra air towards the horizon
/// changes them.
/// </para>
/// </remarks>
public static class SkyAtmosphere
{
    /// <summary>Extinction per airmass in magnitudes, red, green and blue: blue goes first.</summary>
    public const double ExtinctionRed = 0.06;
    public const double ExtinctionGreen = 0.10;
    public const double ExtinctionBlue = 0.17;

    /// <summary>How much a full daylight sky veils a body at the zenith.</summary>
    public const double DayVeilAtZenith = 0.25;

    /// <summary>How much the daylight sky takes off red and green, which reads as a slight blue.</summary>
    public const float DayTintRed = 0.12f;
    public const float DayTintGreen = 0.05f;

    /// <summary>The image motion at the zenith, in degrees. Only an eyepiece shows it.</summary>
    public const double SeeingAtZenithDeg = 0.002;

    /// <summary>The image motion never exceeds this, however low the body.</summary>
    public const double SeeingMaxDeg = 0.01;

    /// <summary>
    /// Relative air path through the atmosphere, 1 at the zenith and about 38 at the horizon
    /// (Kasten and Young, 1989). Below the horizon it is held at the horizon's value.
    /// </summary>
    public static double Airmass(double altitudeDeg)
    {
        var altitude = Math.Clamp(altitudeDeg, 0.0, 90.0);
        var sine = Math.Sin(altitude * Math.PI / 180.0);
        return 1.0 / (sine + (0.50572 * Math.Pow(altitude + 6.07995, -1.6364)));
    }

    /// <summary>What the extra air below the zenith lets through, per channel, 0 to 1.</summary>
    public static (double Red, double Green, double Blue) Transmission(double altitudeDeg)
    {
        var extra = Math.Max(0.0, Airmass(altitudeDeg) - 1.0);
        return (
            Math.Pow(10.0, -0.4 * ExtinctionRed * extra),
            Math.Pow(10.0, -0.4 * ExtinctionGreen * extra),
            Math.Pow(10.0, -0.4 * ExtinctionBlue * extra));
    }

    /// <summary>
    /// How much of a body the daylight sky hides along this path, 0 to 1: <see cref="DayVeilAtZenith"/>
    /// overhead in full daylight, thickening with the airmass.
    /// </summary>
    public static double DayVeil(double altitudeDeg, double daylight)
    {
        var depth = -Math.Log(1.0 - DayVeilAtZenith);
        var veil = 1.0 - Math.Exp(-depth * Airmass(altitudeDeg));
        return Math.Clamp(daylight, 0.0, 1.0) * veil;
    }

    /// <summary>
    /// The day veil beyond what the zenith already has, as an opacity factor: 1 overhead, smaller
    /// towards the horizon. The renderers already decide how a body stands against a daylit sky at
    /// the zenith; this only adds the thicker air below it.
    /// </summary>
    public static double HorizonDayOpacity(double altitudeDeg, double daylight)
    {
        var zenith = 1.0 - DayVeil(90.0, daylight);
        if (zenith <= 1e-9)
        {
            return 0.0;
        }

        return Math.Clamp((1.0 - DayVeil(altitudeDeg, daylight)) / zenith, 0.0, 1.0);
    }

    /// <summary>What cloud and fog leave of a body, 0 to 1.</summary>
    public static float WeatherOpacity(SkyAir air)
        => (float)Math.Clamp(1.0 - SkyWeather.WeatherVeil(air.CloudDensity, air.FogRatio, air.WeatherFog), 0.0, 1.0);

    /// <summary>The whole look of a body at this altitude, in this air.</summary>
    public static AtmosphereLook LookAt(double altitudeDeg, SkyAir air)
    {
        var (red, green, blue) = Transmission(altitudeDeg);
        var daylight = (float)Math.Clamp(air.Daylight, 0.0, 1.0);
        var opacity = HorizonDayOpacity(altitudeDeg, air.Daylight) * WeatherOpacity(air);
        return new AtmosphereLook(
            (float)red * (1f - (DayTintRed * daylight)),
            (float)green * (1f - (DayTintGreen * daylight)),
            (float)blue,
            (float)Math.Clamp(opacity, 0.0, 1.0));
    }

    /// <summary>How far the seeing moves a body at this altitude, in degrees.</summary>
    public static double SeeingAmplitudeDeg(double altitudeDeg)
        => Math.Min(SeeingMaxDeg, SeeingAtZenithDeg * Math.Pow(Airmass(altitudeDeg), 0.6));

    /// <summary>
    /// The seeing's offset at this moment, in degrees, across and along the body's own vertical.
    /// A few incommensurate waves, so it never visibly repeats; the seed only shifts their phases.
    /// </summary>
    public static (double X, double Y) SeeingOffsetDeg(double seconds, int seed, double altitudeDeg)
    {
        var amplitude = SeeingAmplitudeDeg(altitudeDeg);
        var phase = (seed & 0xffff) * 0.000137;
        var x = (0.55 * Math.Sin((seconds * 8.17) + (phase * 31.0)))
                + (0.30 * Math.Sin((seconds * 17.9) + (phase * 57.0)))
                + (0.15 * Math.Sin((seconds * 35.3) + (phase * 89.0)));
        var y = (0.55 * Math.Sin((seconds * 9.43) + (phase * 43.0)))
                + (0.30 * Math.Sin((seconds * 21.1) + (phase * 67.0)))
                + (0.15 * Math.Sin((seconds * 31.7) + (phase * 97.0)));
        return (x * amplitude, y * amplitude);
    }
}
