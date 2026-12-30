using Vector3 = System.Numerics.Vector3;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace AstraTerra.Astronomy;

/// <summary>
/// Holds the parent giant that lights this world, and works out what it is doing to the light at a
/// given place and moment.
/// </summary>
/// <remarks>
/// <para>
/// One instance per side. The server needs this as much as the client does -- what lights the
/// ground is what decides whether things spawn on it, whether crops grow, and how cold the night
/// gets -- so the giant is handed to both, and neither is authoritative over the other: they are
/// each running the same arithmetic on the same authored numbers, which is what keeps a dedicated
/// server and its clients agreeing about how dark it is.
/// </para>
/// <para>
/// With no giant registered every method here is the identity, so a planet world, a world whose
/// generator supplied nothing, and a server that has switched this off all take the same path: the
/// vanilla value, returned untouched.
/// </para>
/// </remarks>
public sealed class NearBodyLightController
{
    /// <summary>
    /// What is left of daylight at the bottom of a total eclipse.
    /// </summary>
    /// <remarks>
    /// Not zero, and for the reason a totally eclipsed moon is copper rather than invisible: the
    /// eclipsing body has an atmosphere, and the ring of it around the disc refracts sunlight into
    /// the shadow. A giant is a very large atmosphere. This is what stops totality reading as
    /// somebody switching the world off, and it is small enough that the night rules of the game
    /// still take hold under it.
    /// </remarks>
    public const double EclipseRefractionFloor = 0.05;

    /// <summary>
    /// How finely the cached answer is allowed to age, in world days.
    /// </summary>
    /// <remarks>
    /// <c>GetDayLightStrength</c> is called from the block-light path, which means it is called for
    /// every lit block query the game makes, and the arithmetic behind it is a handful of
    /// transcendentals. None of that changes meaningfully inside a thousandth of a day -- about
    /// twenty seconds of game time -- so the answer is worked out once per tick's worth of time and
    /// per region of ground, and read back after that.
    /// </remarks>
    public const double CacheQuantumDays = 0.001;

    /// <summary>
    /// How far an observer may move before the cached answer is worked out again, in blocks.
    /// </summary>
    /// <remarks>
    /// The giant hangs over one patch of the world, so where the observer stands genuinely changes
    /// how high it is -- but over a chunk's width it changes it by far less than the light scale
    /// can show. A region rather than a block keeps the lighting pass off the trigonometry.
    /// </remarks>
    public const double CacheQuantumBlocks = 128.0;

    private readonly object gate = new();
    private readonly NearBodyIlluminationCache illuminationCache;
    private IWorldAccessor? world;
    private System.Func<double, double>? longitudeOf;
    private System.Func<long>? solarRevisionOf;
    private System.Func<object?>? solarDelegateOf;
    private long observedSolarRevision;
    private object? observedSolarDelegate;
    private NearBodyLightSource? source;
    private bool enabled = true;

    // Written by the client's tick, read by every lighting query on any thread. One float, so a
    // reader sees either the old share or the new one, never a torn value.
    private float planetshineWeatherShare = 1f;

    // How bright the observer's sky is, eclipse included but planetshine left out. NaN until the
    // client's calendar has been through ApplyForObserver once.
    private float observerSkyLight = float.NaN;

    public NearBodyLightController(int cacheCapacity = NearBodyIlluminationCache.DefaultCapacity)
    {
        illuminationCache = new NearBodyIlluminationCache(cacheCapacity);
    }

    /// <summary>The bounded region cache used by this side's controller.</summary>
    public NearBodyIlluminationCache Cache => illuminationCache;

    /// <summary>Whether anything here will change a light value.</summary>
    public bool IsActive => enabled && source is not null && world is not null;

    /// <summary>The giant currently lighting this world, if there is one.</summary>
    public NearBodyLightSource? Source => source;

    /// <summary>
    /// Binds this controller to a world and to that side's idea of observer longitude.
    /// </summary>
    /// <param name="boundWorld">The world whose ground is being lit.</param>
    /// <param name="observerLongitude">
    /// Longitude in degrees for a world X, or null to fall back to <see cref="ObserverLongitude"/>.
    /// </param>
    /// <remarks>
    /// The longitude has to be supplied rather than read from <see cref="ObserverLongitude"/>,
    /// which is client-scope state that only the client's installer fills in. A dedicated server
    /// would read zero from it while its own sun was being shifted by longitude -- so the giant
    /// would be pinned to the prime meridian for the code that decides what spawns, while every
    /// client saw it correctly placed. Each side passes its own answer here instead.
    /// </remarks>
    public void Bind(IWorldAccessor boundWorld, System.Func<double, double>? observerLongitude = null)
    {
        ArgumentNullException.ThrowIfNull(boundWorld);
        lock (gate)
        {
            world = boundWorld;
            longitudeOf = observerLongitude;
            illuminationCache.Invalidate();
        }
    }

    /// <summary>
    /// Binds this side's solar lifecycle signals to cache invalidation.
    /// </summary>
    /// <remarks>
    /// The revision handles policy or tilt changes that keep the same installed delegate. The
    /// delegate identity handles another mod replacing the calendar callback. Both providers are
    /// instance-scoped so client and server worlds cannot invalidate one another.
    /// </remarks>
    public void BindSolarState(
        System.Func<long>? solarRevision = null,
        System.Func<object?>? solarDelegate = null)
    {
        lock (gate)
        {
            solarRevisionOf = solarRevision;
            solarDelegateOf = solarDelegate;
            observedSolarRevision = solarRevision?.Invoke() ?? 0L;
            observedSolarDelegate = solarDelegate?.Invoke();
            illuminationCache.Invalidate();
        }
    }

    /// <summary>
    /// Sets, replaces, or clears the giant. Passing null returns the world to vanilla light.
    /// </summary>
    public void SetSource(NearBodyLightSource? replacement)
    {
        lock (gate)
        {
            source = replacement;
            illuminationCache.Invalidate();
        }
    }

    /// <summary>Turns the whole effect off without forgetting which giant this world has.</summary>
    public void SetEnabled(bool value)
    {
        lock (gate)
        {
            enabled = value;
            illuminationCache.Invalidate();
        }
    }

    public void Reset()
    {
        lock (gate)
        {
            world = null;
            longitudeOf = null;
            source = null;
            solarRevisionOf = null;
            solarDelegateOf = null;
            observedSolarRevision = 0;
            observedSolarDelegate = null;
            illuminationCache.Invalidate();
        }
    }

    /// <summary>
    /// Invalidates cached illumination after a solar policy, delegate, or world-tilt change.
    /// </summary>
    /// <remarks>
    /// This is intentionally instance-scoped. Integrated single-player has independent client
    /// and server controllers in one process, so a static invalidation signal could clear one side
    /// while leaving the other side stale or clear an unrelated world.
    /// </remarks>
    public void Invalidate()
    {
        lock (gate)
        {
            illuminationCache.Invalidate();
        }
    }

    /// <summary>
    /// The day-light strength an observer at <paramref name="x"/>, <paramref name="z"/> actually
    /// has, given what vanilla worked out without knowing about the giant.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The two terms go on in the order the sky applies them. The eclipse comes off the sunlit
    /// value first, because a covered sun is simply less sun. Planetshine is then compared against
    /// what is left rather than added to it -- the same way vanilla compares its moonlight against
    /// its sunlight -- because these are two lights on one landscape, and the brighter one is what
    /// you see by.
    /// </para>
    /// <para>
    /// Both terms are floored at nothing and the result is never allowed above what vanilla would
    /// have returned at noon, so no path through here can brighten a day.
    /// </para>
    /// </remarks>
    public float Apply(IGameCalendar? calendar, double x, double z, float vanillaStrength)
    {
        if (calendar is null || !IsActive)
        {
            return vanillaStrength;
        }

        var illumination = IlluminationAt(calendar, x, z);
        var share = Volatile.Read(ref planetshineWeatherShare);
        if (share < 1f && illumination != NearBodyIllumination.None)
        {
            illumination = illumination with { PlanetshineStrength = illumination.PlanetshineStrength * share };
        }

        return Combine(vanillaStrength, illumination);
    }

    /// <summary>
    /// How much of the giant's reflected light gets through the weather, 1 under a clear sky.
    /// </summary>
    /// <remarks>
    /// Applied after the cache, which is keyed on time and place only: the weather changes on its
    /// own clock, and a cloud deck dims planetshine exactly as it dims a full moon. Only the client
    /// sets it; the server keeps lighting for spawning and growth as it was.
    /// </remarks>
    public void SetPlanetshineWeatherShare(double share)
        => Volatile.Write(ref planetshineWeatherShare, (float)Math.Clamp(share, 0.0, 1.0));

    /// <summary>The share last set by <see cref="SetPlanetshineWeatherShare"/>.</summary>
    public float PlanetshineWeatherShare => Volatile.Read(ref planetshineWeatherShare);

    /// <summary>
    /// <see cref="Apply"/> for the player's own position, which also keeps the sky's brightness
    /// there for the renderers.
    /// </summary>
    /// <remarks>
    /// The calendar's day-light strength is the light on the ground, and under a full giant that is
    /// half a day's worth at midnight. The sky itself is still black: planetshine lights what it
    /// falls on, not the air between the observer and the stars. Anything that asks "how bright is
    /// the sky behind this body?" must read <see cref="ObserverSkyLight"/> instead, or a moon
    /// crossing a giant at night is drawn as if against a daytime sky and goes translucent.
    /// </remarks>
    public float ApplyForObserver(IGameCalendar? calendar, double x, double z, float vanillaStrength)
    {
        if (calendar is null || !IsActive)
        {
            Volatile.Write(ref observerSkyLight, float.NaN);
            return vanillaStrength;
        }

        var illumination = IlluminationAt(calendar, x, z);
        Volatile.Write(ref observerSkyLight, SkyStrength(vanillaStrength, illumination));
        return Apply(calendar, x, z, vanillaStrength);
    }

    /// <summary>
    /// The sky's own brightness at the observer, NaN when nothing has been worked out: the caller
    /// then falls back to the calendar's day-light strength.
    /// </summary>
    public float ObserverSkyLight => IsActive ? Volatile.Read(ref observerSkyLight) : float.NaN;

    /// <summary>
    /// What the eclipse leaves of the sky's daylight, with planetshine left out: the sky a body is
    /// seen against, not the light on the ground.
    /// </summary>
    public static float SkyStrength(float vanillaStrength, NearBodyIllumination illumination)
        => Combine(vanillaStrength, illumination with { PlanetshineStrength = 0.0 });

    /// <summary>
    /// Puts the giant's two terms onto the value vanilla worked out without knowing about it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The order is the sky's own. The eclipse comes off the sunlit value first, because a covered
    /// sun is simply less sun, and what survives totality is the ring of the giant's atmosphere
    /// rather than nothing. Planetshine is then compared against what is left rather than added to
    /// it -- the same way vanilla compares its moonlight against its sunlight -- because these are
    /// two lights on one landscape and the brighter one is what you see by.
    /// </para>
    /// <para>
    /// Nothing here can brighten a day, and the two terms cannot rescue each other: a giant that is
    /// eclipsing the sun is by definition new, so its own light is already zero when the eclipse
    /// term is at its largest.
    /// </para>
    /// </remarks>
    public static float Combine(float vanillaStrength, NearBodyIllumination illumination)
    {
        if (illumination == NearBodyIllumination.None)
        {
            return vanillaStrength;
        }

        var eclipsed = vanillaStrength * (1.0 - illumination.SolarObscuration);
        if (illumination.SolarObscuration > 0.0)
        {
            eclipsed = Math.Max(eclipsed, Math.Min(vanillaStrength, EclipseRefractionFloor));
        }

        return (float)Math.Clamp(
            Math.Max(eclipsed, illumination.PlanetshineStrength),
            0.0,
            Math.Max(vanillaStrength, NearBodyLight.MaxPlanetshineLight));
    }

    /// <summary>
    /// Where the client's own light should be worked out for: wherever the player is standing.
    /// </summary>
    /// <remarks>
    /// The server has no single observer and never asks -- it is handed a position for every query
    /// it makes -- so this is the client's question alone, and it answers the world origin before a
    /// player exists, which is a moment nothing is rendered in anyway.
    /// </remarks>
    public (double x, double z) ObserverPosition()
    {
        IWorldAccessor? boundWorld;
        lock (gate)
        {
            boundWorld = world;
        }

        return boundWorld is Vintagestory.API.Client.IClientWorldAccessor client
            && client.Player?.Entity?.Pos is { } position
                ? (position.X, position.Z)
                : (0.0, 0.0);
    }

    /// <summary>Where the giant is and what it is doing, for this place and this moment.</summary>
    /// <remarks>
    /// The cache holds one answer per time bucket, worked out at the bucket's start, and this
    /// blends the two buckets either side of the moment. Read straight from one bucket, the light
    /// moved in steps of a thousandth of a day, which is a visible jump whenever it is changing
    /// fast -- through an eclipse it was most of the partial phase in one step.
    /// </remarks>
    public NearBodyIllumination IlluminationAt(IGameCalendar calendar, double x, double z)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        var totalDays = calendar.TotalDays;
        var position = totalDays / CacheQuantumDays;
        var bucket = (long)Math.Floor(position);
        var fraction = Math.Clamp(position - bucket, 0.0, 1.0);
        var before = SampleBucket(calendar, bucket, x, z);
        return fraction <= 0.0
            ? before
            : Blend(before, SampleBucket(calendar, bucket + 1, x, z), fraction);
    }

    /// <summary>Linear blend between two answers, 0 giving the first and 1 the second.</summary>
    public static NearBodyIllumination Blend(NearBodyIllumination from, NearBodyIllumination to, double t)
    {
        if (from == to)
        {
            return from;
        }

        t = Math.Clamp(t, 0.0, 1.0);
        return new NearBodyIllumination(
            from.PlanetshineStrength + ((to.PlanetshineStrength - from.PlanetshineStrength) * t),
            from.SolarObscuration + ((to.SolarObscuration - from.SolarObscuration) * t));
    }

    // One bucket's answer, worked out at the bucket's start so that neighbouring buckets blend
    // into each other whichever moment first asked for them.
    private NearBodyIllumination SampleBucket(IGameCalendar calendar, long bucket, double x, double z)
    {
        NearBodyLightSource? giant;
        IWorldAccessor? boundWorld;
        System.Func<double, double>? longitude;
        double totalDays;
        int daysPerYear;
        double hoursPerDay;
        System.Func<double, double>? latitude;
        NearBodyIlluminationCacheKey key;
        long generation;
        lock (gate)
        {
            if (!enabled)
            {
                return NearBodyIllumination.None;
            }

            RefreshSolarState();

            giant = source;
            boundWorld = world;
            longitude = longitudeOf;
            totalDays = bucket * CacheQuantumDays;
            key = NearBodyIlluminationCacheKey.ForBucket(bucket, x, z);
            if (illuminationCache.TryGet(key, out var cached))
            {
                return cached;
            }

            // These values are captured only on a miss. In particular, do not allocate a
            // latitude adapter on every warm hit in the game's hot lighting path.
            daysPerYear = Math.Max(1, calendar.DaysPerYear);
            hoursPerDay = Math.Max(1.0, calendar.HoursPerDay);
            latitude = calendar.OnGetLatitude is null
                ? null
                : new System.Func<double, double>(calendar.OnGetLatitude);
            generation = illuminationCache.CaptureGeneration();
        }

        if (giant is null || boundWorld is null)
        {
            return NearBodyIllumination.None;
        }

        var measurementStarted = illuminationCache.MetricsEnabled
            ? System.Diagnostics.Stopwatch.GetTimestamp()
            : 0L;
        var value = Compute(
            giant,
            boundWorld,
            longitude,
            calendar,
            x,
            z,
            totalDays,
            daysPerYear,
            hoursPerDay,
            latitude);
        if (measurementStarted != 0L)
        {
            illuminationCache.RecordCompute(
                System.Diagnostics.Stopwatch.GetTimestamp() - measurementStarted);
        }

        lock (gate)
        {
            RefreshSolarState();
            if (illuminationCache.TryPublish(key, value, generation))
            {
                return value;
            }
        }

        // A setter invalidated this generation while the expensive calculation was in flight.
        // Do not retry against the caller's potentially old calendar after a world bind; the
        // next game query will snapshot the new world's state and compute it safely.
        return NearBodyIllumination.None;
    }

    // Called under gate before lookup and publication: a solar update during Compute must also
    // invalidate the captured generation, even when no other lighting query has observed it yet.
    private void RefreshSolarState()
    {
        var revision = solarRevisionOf?.Invoke() ?? 0L;
        var solarDelegate = solarDelegateOf?.Invoke();
        if (revision != observedSolarRevision || !ReferenceEquals(solarDelegate, observedSolarDelegate))
        {
            observedSolarRevision = revision;
            observedSolarDelegate = solarDelegate;
            illuminationCache.Invalidate();
        }
    }

    /// <summary>
    /// Reads the observer's place and moment off the game, then hands over to
    /// <see cref="IlluminationFor"/>, which is where the actual work is.
    /// </summary>
    private static NearBodyIllumination Compute(
        NearBodyLightSource giant,
        IWorldAccessor boundWorld,
        System.Func<double, double>? longitudeOf,
        IGameCalendar calendar,
        double x,
        double z,
        double totalDays,
        int daysPerYear,
        double hoursPerDay,
        System.Func<double, double>? latitudeOf)
    {
        var sun = calendar.GetSunPosition(new Vec3d(x, boundWorld.SeaLevel, z), totalDays)
            .Clone()
            .Normalize();

        return IlluminationFor(
            giant,
            LatitudeMapper.MapGameLatitude(
                z,
                latitudeOf),
            longitudeOf?.Invoke(x) ?? ObserverLongitude.ForObserver(x, boundWorld),
            totalDays,
            daysPerYear,
            hoursPerDay,
            new SkyDirection(sun.X, sun.Y, sun.Z));
    }

    /// <summary>
    /// Puts the giant into an observer's sky and asks <see cref="NearBodyLight"/> what that means.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The placement is the same one the near-body renderer uses, and deliberately so: the giant
    /// that lights the ground has to be the giant the player can see hanging there, at the same
    /// height and the same phase. Two placements would eventually disagree, and the disagreement
    /// would show up as a full giant over a dark landscape.
    /// </para>
    /// <para>
    /// Longitude is a parameter rather than something read from the world, because the two sides
    /// answer it differently -- see <see cref="Bind"/> -- and because it genuinely changes the
    /// answer: the giant hangs over one patch of ground, so an observer far enough east has it low
    /// or not up at all, and their nights are darker for it.
    /// </para>
    /// </remarks>
    public static NearBodyIllumination IlluminationFor(
        NearBodyLightSource giant,
        double latitudeDeg,
        double longitudeDeg,
        double totalDays,
        int daysPerYear,
        double hoursPerDay,
        SkyDirection sunDirection)
    {
        ArgumentNullException.ThrowIfNull(giant);
        var localSidereal = CelestialMath.GetVanillaAlignedLocalSiderealAngle(
            totalDays,
            daysPerYear,
            hoursPerDay,
            longitudeDeg);

        // The giant does not move over the ground, so its right ascension has to run with the
        // sidereal clock to keep it there -- the same correction the renderer applies, and for the
        // same reason.
        var rightAscension = CelestialMath.NormalizeDegrees(
            localSidereal - longitudeDeg - giant.HourAngleDeg);
        var horizontal = CelestialMath.GetHorizontalCoordinates(
            rightAscension,
            giant.DeclinationDeg,
            latitudeDeg,
            localSidereal);
        var (gx, gy, gz) = SkyProjection.GetWorldDirection(horizontal.AzimuthDeg, horizontal.AltitudeDeg);

        var result = NearBodyLight.Illumination(
            giant,
            new SkyDirection(gx, gy, gz),
            horizontal.AltitudeDeg,
            sunDirection);
        if (giant.EclipseGeometry is not { } geometry || result.SolarObscuration >= 1)
        {
            return result;
        }

        var bodies = NearBodyRenderModel.Place(geometry, totalDays, latitudeDeg, localSidereal,
            sunDirection, longitudeDeg, includeHidden: true);
        return result with { SolarObscuration = SolarCoverage(bodies, sunDirection, result.SolarObscuration) };
    }

    // Only pay for disc sampling during a possible ring or sibling contact. Use the union of
    // silhouettes, so overlapping moons never double-count a blocked part of the sun.
    internal static double SolarCoverage(IReadOnlyList<PlacedNearBody> bodies, SkyDirection direction, double globe)
    {
        var contact = false;
        foreach (var body in bodies)
        {
            if (body.Body.Face.Ring is null && body.Body.Kind == NearBodyKind.ParentPlanet) continue;
            var reach = body.Body.Face.Ring is null ? body.GlobeAngularDiameterDeg
                : 2 * NearBodyRenderModel.AngularReach(body.Body, body.AngularDiameterDeg);
            if (2 * NearBodyLight.SeparationDeg(body.Direction, direction) <= reach + NearBodyLight.SunAngularDiameterDeg)
            {
                contact = true;
                break;
            }
        }
        if (!contact) return globe;

        var casters = bodies.Select(b => new NearBodyShadows(b)).ToArray();
        var sun = NearBodyShadows.Vector(direction);
        var reference = Math.Abs(sun.Y) > .99 ? Vector3.UnitZ : Vector3.UnitY;
        var right = Vector3.Normalize(Vector3.Cross(sun, reference));
        var up = Vector3.Cross(right, sun);
        const int samples = 128;
        double covered = 0;
        for (var i = 0; i < samples; i++)
        {
            var radius = .004625f * MathF.Sqrt((i + .5f) / samples);
            var (sin, cos) = MathF.SinCos(i * 2.3999632f);
            var ray = Vector3.Normalize(sun + radius * (cos * right + sin * up));
            var transmission = 1.0;
            foreach (var caster in casters)
            {
                transmission *= caster.SkyTransmission(ray);
                if (transmission <= 0) break;
            }
            covered += 1 - transmission;
        }
        return Math.Max(globe, covered / samples);
    }

}
