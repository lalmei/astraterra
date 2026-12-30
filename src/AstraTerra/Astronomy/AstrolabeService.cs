using AstraTerra.Constellations;
using AstraTerra.Observation;
using AstraTerra.Infrastructure;

namespace AstraTerra.Astronomy;

public enum AstrolabeMotionState
{
    Rising,
    Culminating,
    Setting,
    BelowHorizon,
    NeverRises
}

public enum AstrolabeHorizonClass
{
    Normal,
    Circumpolar,
    NeverRises
}

public enum AstrolabeTargetKind
{
    Constellation,
    Planet,
    Comet
}

/// <summary>
/// Something the astrolabe can be pointed at.
/// </summary>
/// <remarks>
/// Carries an ephemeris rather than a right ascension and declination, because the instrument's whole
/// purpose is answering questions about other times: it scrolls hours and days ahead, and a planet is
/// somewhere else by then. A recorded figure supplies a <see cref="FixedEphemeris"/> and behaves
/// exactly as it always has.
/// </remarks>
/// <param name="SourceId">Stable within its kind: the journal record's id, or the planet's catalog id.</param>
/// <param name="StarCount">Stars in the recorded figure. Zero for anything that is not a constellation.</param>
/// <param name="Provenance">
/// What the answer rests on, in one phrase. Filled in by whoever holds the observer's book, because
/// that is where the evidence lives; empty means the instrument is not claiming any.
/// </param>
/// <param name="Confidence">How far this target's answers should be trusted. See <see cref="ObservationConfidence"/>.</param>
public sealed record AstrolabeTarget(
    AstrolabeTargetKind Kind,
    string SourceId,
    string DisplayName,
    ISkyEphemeris Ephemeris,
    int StarCount,
    string Provenance = "",
    ObservationConfidence Confidence = ObservationConfidence.None)
{
    /// <summary>The recorded lines of a figure, to draw it by. Empty for anything that is a single point.</summary>
    public IReadOnlyList<AstrolabeFigureLine> Figure { get; init; } = [];

    /// <summary>A target that does not move, which is every target the astrolabe used to have.</summary>
    public static AstrolabeTarget Fixed(
        AstrolabeTargetKind kind,
        string sourceId,
        string displayName,
        double rightAscensionDeg,
        double declinationDeg,
        int starCount = 0)
        => new(
            kind,
            sourceId,
            displayName,
            // Magnitude is not something the astrolabe reads; it reports position and timing.
            new FixedEphemeris(new EquatorialCoordinates(rightAscensionDeg, declinationDeg), visualMagnitude: 0),
            starCount);
}

/// <summary>One line of a recorded figure, star to star.</summary>
public readonly record struct AstrolabeFigureLine(EquatorialCoordinates Start, EquatorialCoordinates End);

/// <param name="Coordinates">Where the target was at the moment read, which for a planet is not where it will be.</param>
/// <param name="TransitAltitudeDeg">How high it stands at that next transit. Negative when it never rises.</param>
/// <param name="HoursUntilRise">Null when it does not cross the horizon: it never sets, or never rises.</param>
/// <param name="HoursUntilSet">Null on the same terms as <paramref name="HoursUntilRise"/>.</param>
public sealed record AstrolabeReading(
    AstrolabeTarget Target,
    EquatorialCoordinates Coordinates,
    double AzimuthDeg,
    double AltitudeDeg,
    AstrolabeMotionState MotionState,
    AstrolabeHorizonClass HorizonClass,
    double HoursUntilTransit,
    double SiderealCycleHours,
    double TransitAltitudeDeg,
    double? HoursUntilRise,
    double? HoursUntilSet);

public static class AstrolabeService
{
    private const double MotionSampleHours = 0.05;
    private const double CulminationWindowHours = 0.5;

    /// <summary>See <see cref="HoursUntilNextEvent"/>. The search has to start later than an answer lands.</summary>
    private const double EventSearchDelayHours = 0.05;
    private const double EventLandingHours = 0.02;

    /// <summary>Re-solves of the transit against the ephemeris. See <see cref="SolveHoursUntil"/>.</summary>
    private const int TransitSolvePasses = 4;

    /// <summary>A correction smaller than this, in hours, ends the solve early. About a world second.</summary>
    private const double TransitToleranceHours = 1.0 / 3600.0;

    public static IReadOnlyList<AstrolabeTarget> BuildTargets(ConstellationJournal journal, StarCatalog catalog)
    {
        var targets = new List<AstrolabeTarget>();

        foreach (var record in journal.Constellations.OrderBy(record => record.Id))
        {
            var stars = record.Edges
                .SelectMany(edge => new[] { edge.A, edge.B })
                .Distinct()
                .Where(catalog.StarsByHip.ContainsKey)
                .Select(hip => catalog.StarsByHip[hip])
                .ToList();
            if (stars.Count == 0)
            {
                continue;
            }

            targets.Add(AstrolabeTarget.Fixed(
                AstrolabeTargetKind.Constellation,
                record.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ConstellationBookService.FormatDisplayName(record),
                AverageCircularDegrees(stars.Select(star => star.RightAscensionDeg)),
                stars.Average(star => star.DeclinationDeg),
                stars.Count) with
            {
                Figure = record.Edges
                    .Where(edge => catalog.StarsByHip.ContainsKey(edge.A) && catalog.StarsByHip.ContainsKey(edge.B))
                    .Select(edge => new AstrolabeFigureLine(
                        Position(catalog.StarsByHip[edge.A]),
                        Position(catalog.StarsByHip[edge.B])))
                    .ToList()
            });
        }

        return targets;

        static EquatorialCoordinates Position(StarCatalogEntry star) => new(star.RightAscensionDeg, star.DeclinationDeg);
    }

    /// <summary>
    /// The naked-eye planets as astrolabe targets, in catalog order.
    /// </summary>
    /// <remarks>
    /// Every planet is listed, not only the ones currently up, exactly as a recorded constellation is
    /// listed whether or not it has risen. Telling an observer that Saturn is below the horizon and
    /// transits in nine hours is the instrument working, not failing.
    /// <para>
    /// Each planet gets its own cached ephemeris, so build this once and keep it: the astrolabe asks
    /// about forecast times while the sky renderer asks about now, and two callers sharing one cache
    /// would miss on every frame.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<AstrolabeTarget> BuildPlanetTargets(
        PlanetCatalog planets,
        int daysPerYear,
        double hoursPerDay)
    {
        ArgumentNullException.ThrowIfNull(planets);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(daysPerYear);
        if (hoursPerDay <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(hoursPerDay), hoursPerDay, "Hours per day must be positive.");
        }

        // The catalog's own name is deliberately not carried here. A wanderer has no name until an
        // observer writes one in a book, so the caller resolves it from whatever book is in hand —
        // which also keeps this list valid when that book changes.
        return planets.Planets
            .Select(planet => new AstrolabeTarget(
                AstrolabeTargetKind.Planet,
                planet.Id,
                PlanetJournal.UnidentifiedDisplayName,
                new CachedSkyEphemeris(new PlanetEphemeris(planet, planets.Observer, daysPerYear), hoursPerDay),
                StarCount: 0))
            .ToList();
    }

    /// <summary>
    /// The authored comets as astrolabe targets, in catalog order.
    /// </summary>
    /// <remarks>
    /// Every comet is listed, including the ones that are years away — which is the point. A comet
    /// that is simply absent from the list teaches an observer nothing; one the instrument says is
    /// three hundred days out is something to plan a journey around. The caller decides how to
    /// present a comet that is not here yet; what it gets from here is the same target a planet is.
    /// </remarks>
    public static IReadOnlyList<AstrolabeTarget> BuildCometTargets(
        CometCatalog comets,
        int daysPerYear,
        double hoursPerDay)
    {
        ArgumentNullException.ThrowIfNull(comets);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(daysPerYear);
        if (hoursPerDay <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(hoursPerDay), hoursPerDay, "Hours per day must be positive.");
        }

        return comets.Comets
            .Select(comet => new AstrolabeTarget(
                AstrolabeTargetKind.Comet,
                comet.Id,
                comet.DisplayName,
                new CachedSkyEphemeris(new CometEphemeris(comet, daysPerYear), hoursPerDay),
                StarCount: 0))
            .ToList();
    }

    public static AstrolabeReading Read(
        AstrolabeTarget target,
        double latitudeDeg,
        double totalDays,
        int daysPerYear,
        double hoursPerDay,
        double longitudeDeg)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(daysPerYear);
        if (hoursPerDay <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(hoursPerDay), hoursPerDay, "Hours per day must be positive.");
        }

        ArgumentNullException.ThrowIfNull(target);

        var localSiderealDeg = CelestialMath.GetVanillaAlignedLocalSiderealAngle(
            totalDays,
            daysPerYear,
            hoursPerDay,
            longitudeDeg);
        var equatorial = target.Ephemeris.PositionAt(totalDays);
        var coordinates = CelestialMath.GetHorizontalCoordinates(
            equatorial.RightAscensionDeg,
            equatorial.DeclinationDeg,
            latitudeDeg,
            localSiderealDeg);
        var horizonClass = ClassifyHorizon(latitudeDeg, equatorial.DeclinationDeg);
        var rotationRateDegPerHour = SiderealRotationRateDegPerHour(daysPerYear, hoursPerDay);
        var siderealCycleHours = 360.0 / rotationRateDegPerHour;

        double? Solve(Func<double, double?> hourAngleAt) => SolveHoursUntil(
            hourAngleAt,
            target,
            equatorial,
            localSiderealDeg,
            totalDays,
            daysPerYear,
            hoursPerDay,
            longitudeDeg,
            rotationRateDegPerHour);

        var hoursUntilTransit = Solve(_ => 0.0)!.Value;
        var transitDeclinationDeg = target.Ephemeris.PositionAt(totalDays + (hoursUntilTransit / hoursPerDay)).DeclinationDeg;
        var hoursUntilRise = Solve(declinationDeg => -HorizonHourAngleDeg(latitudeDeg, declinationDeg));
        var hoursUntilSet = Solve(declinationDeg => HorizonHourAngleDeg(latitudeDeg, declinationDeg));

        var motionState = ClassifyMotion(
            target,
            latitudeDeg,
            totalDays,
            daysPerYear,
            hoursPerDay,
            longitudeDeg,
            coordinates.AltitudeDeg,
            hoursUntilTransit,
            siderealCycleHours,
            horizonClass);

        return new AstrolabeReading(
            target,
            equatorial,
            coordinates.AzimuthDeg,
            coordinates.AltitudeDeg,
            motionState,
            horizonClass,
            hoursUntilTransit,
            siderealCycleHours,
            90.0 - Math.Abs(latitudeDeg - transitDeclinationDeg),
            hoursUntilRise,
            hoursUntilSet);
    }

    /// <summary>
    /// Hours until just after the target next rises or sets, or null when it never comes up. One that
    /// never sets has neither to wait for, so it answers with the next time it stands highest.
    /// </summary>
    /// <remarks>
    /// The answer lands a moment past the event, so the reading there already says which side of the
    /// horizon the target is on, and the search starts a little later still. Asking again from the
    /// answer therefore gives the following event rather than the same one.
    /// </remarks>
    public static double? HoursUntilNextEvent(
        AstrolabeTarget target,
        double latitudeDeg,
        double totalDays,
        int daysPerYear,
        double hoursPerDay,
        double longitudeDeg)
    {
        var reading = Read(
            target,
            latitudeDeg,
            totalDays + (EventSearchDelayHours / hoursPerDay),
            daysPerYear,
            hoursPerDay,
            longitudeDeg);
        double? next = reading.HorizonClass switch
        {
            AstrolabeHorizonClass.NeverRises => null,
            AstrolabeHorizonClass.Circumpolar => reading.HoursUntilTransit,
            _ => (reading.HoursUntilRise, reading.HoursUntilSet) switch
            {
                ({ } rise, { } set) => Math.Min(rise, set),
                var (rise, set) => rise ?? set
            }
        };
        return next + EventSearchDelayHours + EventLandingHours;
    }

    /// <summary>
    /// How far either side of the meridian a body at this declination meets the horizon, or null when
    /// its circle never touches it.
    /// </summary>
    public static double? HorizonHourAngleDeg(double latitudeDeg, double declinationDeg)
    {
        var latitude = latitudeDeg * Math.PI / 180.0;
        var declination = declinationDeg * Math.PI / 180.0;
        var cosine = -(Math.Sin(latitude) * Math.Sin(declination)) / (Math.Cos(latitude) * Math.Cos(declination));
        return Math.Abs(cosine) < 1.0 ? Math.Acos(cosine) * 180.0 / Math.PI : null;
    }

    public static string CompassPoint(double azimuthDeg)
    {
        string[] points = ["n", "ne", "e", "se", "s", "sw", "w", "nw"];
        var index = (int)Math.Floor((CelestialMath.NormalizeDegrees(azimuthDeg) + 22.5) / 45.0) % points.Length;
        return AstraLang.Get("compass-" + points[index]);
    }

    private static AstrolabeMotionState ClassifyMotion(
        AstrolabeTarget target,
        double latitudeDeg,
        double totalDays,
        int daysPerYear,
        double hoursPerDay,
        double longitudeDeg,
        double altitudeDeg,
        double hoursUntilTransit,
        double siderealCycleHours,
        AstrolabeHorizonClass horizonClass)
    {
        if (horizonClass == AstrolabeHorizonClass.NeverRises)
        {
            return AstrolabeMotionState.NeverRises;
        }

        if (altitudeDeg < 0)
        {
            return AstrolabeMotionState.BelowHorizon;
        }

        var hoursFromTransit = Math.Min(hoursUntilTransit, siderealCycleHours - hoursUntilTransit);
        if (hoursFromTransit <= CulminationWindowHours)
        {
            return AstrolabeMotionState.Culminating;
        }

        // Sampled through the ephemeris rather than the position already resolved, so a body that
        // moves is compared against where it will actually be.
        var futureTotalDays = totalDays + (MotionSampleHours / hoursPerDay);
        var futureSiderealDeg = CelestialMath.GetVanillaAlignedLocalSiderealAngle(
            futureTotalDays,
            daysPerYear,
            hoursPerDay,
            longitudeDeg);
        var future = target.Ephemeris.PositionAt(futureTotalDays);
        var futureAltitudeDeg = CelestialMath.ClassifyAltitudeDeg(
            future.RightAscensionDeg,
            future.DeclinationDeg,
            latitudeDeg,
            futureSiderealDeg);
        return futureAltitudeDeg > altitudeDeg
            ? AstrolabeMotionState.Rising
            : AstrolabeMotionState.Setting;
    }

    /// <summary>
    /// Hours until the target next reaches an hour angle, solved against where it will be then
    /// rather than where it is now. Zero is the meridian; rising and setting lie either side of it.
    /// </summary>
    /// <param name="hourAngleAt">
    /// The hour angle wanted for a body at a given declination, or null where there is none, which
    /// makes the whole answer null.
    /// </param>
    /// <remarks>
    /// <para>
    /// The first estimate holds the right ascension fixed, which is exact for a recorded figure and
    /// off by minutes for a planet -- but a comet rounding perihelion can move degrees in a night,
    /// and a countdown that reads just as precise for it as for a constellation sends an observer
    /// to the wrong hour with no way to know why. So the estimate is checked: advance the ephemeris
    /// to the estimated transit, measure how far the meridian then is from the target, and correct.
    /// </para>
    /// <para>
    /// The residual is signed and measured against the real sidereal angle at that moment, not
    /// extrapolated at a constant rate. Signed, because a plain 0-360 fold flips a target that has
    /// just transited between "now" and "a full turn from now" as it drifts; real, because sidereal
    /// time here follows the sun's right ascension, which is not quite uniform either. Dividing by
    /// the sidereal rate rather than the true closing rate shrinks the error by the target's drift
    /// over the sky's -- a few hundredths for anything in the catalog -- so a handful of passes
    /// lands within a second. A fixed target agrees with itself on the first pass and stops there.
    /// </para>
    /// </remarks>
    private static double? SolveHoursUntil(
        Func<double, double?> hourAngleAt,
        AstrolabeTarget target,
        EquatorialCoordinates equatorial,
        double localSiderealDeg,
        double totalDays,
        int daysPerYear,
        double hoursPerDay,
        double longitudeDeg,
        double rotationRateDegPerHour)
    {
        if (hourAngleAt(equatorial.DeclinationDeg) is not { } firstHourAngleDeg)
        {
            return null;
        }

        var hours = CelestialMath.NormalizeDegrees(equatorial.RightAscensionDeg + firstHourAngleDeg - localSiderealDeg)
            / rotationRateDegPerHour;

        for (var pass = 0; pass < TransitSolvePasses; pass++)
        {
            var eventDays = totalDays + (hours / hoursPerDay);
            var siderealDeg = CelestialMath.GetVanillaAlignedLocalSiderealAngle(
                eventDays,
                daysPerYear,
                hoursPerDay,
                longitudeDeg);
            var position = target.Ephemeris.PositionAt(eventDays);
            if (hourAngleAt(position.DeclinationDeg) is not { } hourAngleDeg)
            {
                return null;
            }

            var correction = CelestialMath.ShortestAngularDistanceDegrees(
                    siderealDeg,
                    position.RightAscensionDeg + hourAngleDeg)
                / rotationRateDegPerHour;
            hours = Math.Max(0.0, hours + correction);
            if (Math.Abs(correction) < TransitToleranceHours)
            {
                break;
            }
        }

        return hours;
    }

    private static AstrolabeHorizonClass ClassifyHorizon(double latitudeDeg, double declinationDeg)
    {
        var maximumAltitudeDeg = 90.0 - Math.Abs(latitudeDeg - declinationDeg);
        if (maximumAltitudeDeg <= 0)
        {
            return AstrolabeHorizonClass.NeverRises;
        }

        var minimumAltitudeDeg = Math.Abs(latitudeDeg + declinationDeg) - 90.0;
        return minimumAltitudeDeg >= 0
            ? AstrolabeHorizonClass.Circumpolar
            : AstrolabeHorizonClass.Normal;
    }

    private static double SiderealRotationRateDegPerHour(int daysPerYear, double hoursPerDay)
    {
        // 15 deg per solar hour, plus the seasonal drift the sky gains over a year, which makes
        // the sidereal day slightly shorter than the solar day.
        return 15.0 + (360.0 / (daysPerYear * hoursPerDay));
    }

    private static double AverageCircularDegrees(IEnumerable<double> degrees)
    {
        var radians = degrees.Select(value => value * Math.PI / 180.0).ToList();
        var x = radians.Sum(Math.Cos) / radians.Count;
        var y = radians.Sum(Math.Sin) / radians.Count;
        return CelestialMath.NormalizeDegrees(Math.Atan2(y, x) * 180.0 / Math.PI);
    }
}
