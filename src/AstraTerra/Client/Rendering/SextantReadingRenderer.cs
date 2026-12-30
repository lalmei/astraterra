using AstraTerra.Astronomy;
using AstraTerra.Config;
using AstraTerra.Constellations;
using AstraTerra.Observation;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using AstraTerra.Infrastructure;

namespace AstraTerra.Client.Rendering;

public sealed class SextantReadingRenderer : IRenderer
{
    private const double SkyProjectionDistance = 40.0;
    private const float ReadingTopOffset = 64.0f;

    private readonly ICoreClientAPI api;
    private readonly AstraTerraConfig config;
    private StarCatalog? catalog;
    private PlanetCatalog? planetCatalog;
    private CometCatalog? cometCatalog;
    private PlanetRenderModel? planetModel;
    private int planetModelDaysPerYear;
    private double planetModelHoursPerDay;
    private CometRenderModel? cometModel;
    private int cometModelDaysPerYear;
    private NearBodyCatalog nearBodies = NearBodyCatalog.Empty;
    private double[]? cachedViewMatrix;
    private double[]? cachedProjectionMatrix;
    private readonly ConstellationBookClient? bookClient;
    private LoadedTexture? readingTexture;
    private string? readingText;
    private bool sneakWasDown;
    private bool sneakPressed;
    private SightedBody? sightedSun;

    /// <param name="catalog">Null when the star catalog failed to load. Sun and moon sighting still works.</param>
    /// <param name="planetCatalog">Null when the planet catalog failed to load. Everything else still sights.</param>
    /// <param name="cometCatalog">Null when the comet catalog failed to load. Everything else still sights.</param>
    /// <param name="bookClient">Null when there is no book channel. Sighting still reads; it just cannot be written down.</param>
    /// <param name="nearBodies">Empty on a world with an ordinary sky, which is most of them.</param>
    public SextantReadingRenderer(
        ICoreClientAPI api,
        AstraTerraConfig config,
        StarCatalog? catalog,
        PlanetCatalog? planetCatalog = null,
        CometCatalog? cometCatalog = null,
        ConstellationBookClient? bookClient = null,
        NearBodyCatalog? nearBodies = null)
    {
        this.api = api;
        this.config = config;
        this.catalog = catalog;
        this.planetCatalog = planetCatalog;
        this.cometCatalog = cometCatalog;
        this.bookClient = bookClient;
        this.nearBodies = nearBodies ?? NearBodyCatalog.Empty;
    }

    public double RenderOrder => 0.99;

    public int RenderRange => 9999;

    /// <summary>See <see cref="SkyStarSunMoonRenderer.ReplaceCatalog"/>.</summary>
    public void ReplaceCatalog(StarCatalog replacement)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        catalog = replacement;
    }

    /// <summary>See <see cref="SkyStarSunMoonRenderer.ReplacePlanetCatalog"/>.</summary>
    public void ReplacePlanetCatalog(PlanetCatalog? replacement)
    {
        planetCatalog = replacement;
        planetModel = null;
        planetModelDaysPerYear = 0;
        planetModelHoursPerDay = 0;
    }

    /// <summary>See <see cref="SkyStarSunMoonRenderer.ReplaceCometCatalog"/>.</summary>
    public void ReplaceCometCatalog(CometCatalog? replacement)
    {
        cometCatalog = replacement;
        cometModel = null;
        cometModelDaysPerYear = 0;
    }

    /// <summary>See <see cref="AstraTerraModSystem.ReplaceNearBodies"/>.</summary>
    public void ReplaceNearBodies(NearBodyCatalog? replacement)
    {
        nearBodies = replacement ?? NearBodyCatalog.Empty;
    }

    public void OnMouseDown(MouseEvent args)
    {
        if (!SextantReadingState.IsSighting || args.Button != EnumMouseButton.Middle)
        {
            return;
        }

        if (api.World.Player.Entity.Controls.CtrlKey)
        {
            api.ShowChatMessage(SextantReadingState.Optics.Shades.Count == 0
                ? AstraLang.Get("sextant-no-shades")
                : AstraLang.Get("sextant-shade", FormatShade(SextantReadingState.CycleShade())));
            args.Handled = true;
            return;
        }

        var mode = SextantReadingState.CycleGridMode();
        api.ShowChatMessage(AstraLang.Get("sextant-display", FormatGridMode(mode)));
        args.Handled = true;
    }

    public void OnRenderFrame(float deltaTime, EnumRenderStage stage)
    {
        if (stage == EnumRenderStage.Opaque)
        {
            CacheCameraMatrices();
            TrackSneak();
            return;
        }

        if (stage != EnumRenderStage.Ortho || !SextantReadingState.IsSighting)
        {
            return;
        }

        var target = ResolveTarget(out var status);
        RenderReading(status);
        PollRecordObservation(target);
    }

    public void Dispose()
    {
        DeleteReadingTexture();
    }

    /// <summary>What the sight is on, and what the readout says about it either way.</summary>
    private SightedBody? ResolveTarget(out string status)
    {
        if (cachedViewMatrix is null || cachedProjectionMatrix is null)
        {
            status = AstraLang.Get("sextant-no-sight");
            return null;
        }

        if (!HasOpenSkyAbovePlayer())
        {
            status = AstraLang.Get("sextant-blocked");
            return null;
        }

        var sight = SextantReadingState.Sight;
        var arm = AstraLang.Get("sextant-arm", InstrumentResolution.Format(sight.ArmDeg, HeldInstrumentResolutionDeg()));
        if (HorizonLineOffsetPixels() is not { } horizonOffset)
        {
            status = $"{arm} — " + AstraLang.Get("sextant-find-horizon");
            return null;
        }

        var target = FindTargetBody(CollectSightableBodies(), horizonOffset);
        if (target is null)
        {
            var bodies = SextantReadingState.Shade == SextantShade.Sun ? "sextant-bring-sun"
                : CanSightStars() ? "sextant-bring-star"
                : nearBodies.Bodies.Count > 0 ? "sextant-bring-overhead"
                : "sextant-bring-moon";
            status = $"{arm} — " + AstraLang.Get(bodies);
            return null;
        }

        if (!SextantShades.CanRead(SextantReadingState.Shade, ReferenceEquals(target, sightedSun)))
        {
            status = SextantReadingState.Optics.Shades.Contains(SextantShade.Sun)
                ? $"{arm} — " + AstraLang.Get("sextant-sun-swing-filter")
                : $"{arm} — " + AstraLang.Get("sextant-sun-needs-filter");
            return null;
        }

        // Nothing is read until the body touches the horizon. Once it does, the angle is the body's
        // own rather than the arm's, so a steady hand is never what a fixed star appears to move by.
        if (!sight.IsInContact(target.AltitudeDeg, SextantReadingState.Optics.ContactDeg))
        {
            status = sight.GapDeg(target.AltitudeDeg) > 0
                ? $"{arm} — " + AstraLang.Get("sextant-above-line", target.DisplayName)
                : $"{arm} — " + AstraLang.Get("sextant-below-line", target.DisplayName);
            return null;
        }

        // Read to the instrument's own scale, not to a tenth of a degree it may not have. A stick
        // saying 34° is telling the truth about what a stick can see; a stick saying 34.2° is the
        // readout inventing a digit the observer has no way to check.
        status = $"{target.DisplayName} — "
            + AstraLang.Get(
                "sextant-angle",
                InstrumentResolution.Format(target.AltitudeDeg, HeldInstrumentResolutionDeg(), signed: true));
        return target;
    }

    /// <summary>
    /// Writes the current sight into the book when the observer sneaks, the same key the telescope
    /// writes with and for the same reason: right mouse is already held to keep the instrument up.
    /// </summary>
    /// <remarks>
    /// What travels is the reading, never the identity: an altitude, an azimuth, a brightness, the
    /// day and hour, and the latitude the observer stood at. The book keeps a dated entry about a
    /// position; deciding what stood there is the observer's own work, done later by comparing
    /// entries.
    /// </remarks>
    private void PollRecordObservation(SightedBody? target)
    {
        if (!sneakPressed)
        {
            return;
        }

        sneakPressed = false;
        if (target is null || bookClient is null)
        {
            return;
        }

        if (!bookClient.CanMutate(out var message))
        {
            api.ShowChatMessage(message);
            return;
        }

        var calendar = api.World.Calendar;
        var position = api.World.Player.Entity.Pos;
        var latitude = LatitudeMapper.MapGameLatitude(
            position.Z,
            calendar.OnGetLatitude is null ? null : z => calendar.OnGetLatitude(z));
        var longitude = ObserverLongitude.ForObserver(position.X, api.World);

        // How far the sky had turned goes into the entry alongside the angles. Without it the book
        // could only ever compare two sightings taken at the same moment of the same night, which is
        // to say it could not compare anything at all.
        var siderealAngle = CelestialMath.GetVanillaAlignedLocalSiderealAngle(
            calendar.TotalDays,
            Math.Max(1, calendar.DaysPerYear),
            Math.Max(1.0, calendar.HoursPerDay),
            longitude);

        bookClient.SendRecordObservation(
            target.AltitudeDeg,
            target.AzimuthDeg,
            target.VisualMagnitude,
            (int)Math.Floor(calendar.TotalDays),
            calendar.HourOfDay,
            latitude,
            HeldInstrumentResolutionDeg(),
            siderealAngle,
            longitude);
    }

    private void TrackSneak()
    {
        var down = api.World.Player.Entity.Controls.Sneak;
        sneakPressed = down && !sneakWasDown;
        sneakWasDown = down;
    }

    /// <summary>
    /// The sun and moon come straight from Vintage Story, so the sextant measures the bodies the
    /// game actually draws. The sun is a target whenever it is up,
    /// though only the sun filter lets it be read; the moon must also have a lit
    /// phase, which keeps daylight crescents sightable without offering the invisible new moon.
    /// Only the star catalog needs a dark sky.
    /// </summary>
    /// <remarks>
    /// Near bodies sight in daylight for the same reason the sun and moon do: they are drawn in
    /// daylight. A parent giant tens of degrees wide is the most conspicuous thing in a moon world's
    /// sky at noon, and an instrument that could not be pointed at it would be refusing the one
    /// sight that world offers. So they are collected above the dark-sky gate, not inside it.
    /// </remarks>
    private IEnumerable<SightedBody> CollectSightableBodies()
    {
        var calendar = api.World.Calendar;
        var position = api.World.Player.Entity.Pos;

        var sunVector = calendar.GetSunPosition(position.XYZ, calendar.TotalDays);
        var sun = SkyBodyModel.FromWorldDirection(AstraLang.Get("body-sun"), sunVector.X, sunVector.Y, sunVector.Z);
        sightedSun = sun;
        if (sun is not null && sun.AltitudeDeg > 0)
        {
            yield return sun;
        }

        // Nothing else is bright enough to be seen through the sun filter.
        if (SextantReadingState.Shade == SextantShade.Sun)
        {
            yield break;
        }

        var longitude = ObserverLongitude.ForObserver(position.X, api.World);

        // A moon world has no moon of its own, and the near-body pass has already taken Vintage
        // Story's off the sky. Sighting it anyway would hand back an angle to a body that is not
        // there to be seen.
        if (!NearBodyRenderer.HidesVanillaMoon)
        {
            // Sight the moon that is drawn: the disc AstraTerra draws is read at the observer's own
            // time, and vanilla's is not, so the instrument follows whichever one is in the sky.
            var moonTotalDays = LocalMoonTime.MoonTotalDays(
                calendar.TotalDays,
                longitude,
                MoonDiscRenderer.HidesVanillaMoon);
            var moonVector = calendar.GetMoonPosition(position.XYZ, moonTotalDays);
            var moon = SkyBodyModel.FromWorldDirection(AstraLang.Get("body-moon"), moonVector.X, moonVector.Y, moonVector.Z);
            if (moon is not null
                && MoonSightingPolicy.IsSightable(
                    moon.AltitudeDeg,
                    VanillaMoonPhase.BrightnessAt(calendar, moonTotalDays)))
            {
                yield return moon;
            }
        }

        var latitude = LatitudeMapper.MapGameLatitude(position.Z, calendar.OnGetLatitude is null ? null : z => calendar.OnGetLatitude(z));
        var localSiderealAngle = CelestialMath.GetVanillaAlignedLocalSiderealAngle(
            calendar.TotalDays,
            Math.Max(1, calendar.DaysPerYear),
            Math.Max(1.0, calendar.HoursPerDay),
            longitude);

        // Placed exactly as the near-body pass places them, off the same catalog, so the sight lands
        // on the disc that is drawn rather than near it.
        var placedNearBodies = NearBodyRenderModel.Place(
            nearBodies,
            calendar.TotalDays,
            latitude,
            localSiderealAngle,
            new SkyDirection(sunVector.X, sunVector.Y, sunVector.Z));
        foreach (var placed in placedNearBodies)
        {
            yield return SkyBodyModel.FromNearBody(placed);
        }

        // The null check is redundant with CanSightStars, but the compiler cannot see through it.
        if (catalog is null || !CanSightStars())
        {
            yield break;
        }

        var visibleStars = StarRenderModel.ProjectVisibleStars(
            catalog.Stars,
            latitude,
            localSiderealAngle,
            config.StarBrightnessBias,
            visualHorizonCutoffDeg: 0.0);
        foreach (var star in visibleStars)
        {
            yield return SkyBodyModel.FromStar(star);
        }

        // Planets sight under the same dark-sky rule as stars, because that is when the sky renderer
        // draws them: the sextant should only measure what an observer can actually see.
        // A comet sights like anything else once it is up: it is a body with an altitude, and the
        // whole point of the instrument is reading that angle. Unlike a planet it keeps its name
        // without a book — the catalog authors one for it, because a comet is not a discovery a
        // player makes by watching a star wander, it is an event the sky announces.
        var comets = ResolveCometModel(Math.Max(1, calendar.DaysPerYear));
        if (comets is not null)
        {
            var visibleComets = comets.ProjectVisibleComets(
                calendar.TotalDays,
                latitude,
                localSiderealAngle,
                config.StarBrightnessBias,
                new SkyDirection(sunVector.X, sunVector.Y, sunVector.Z),
                visualHorizonCutoffDeg: 0.0);
            foreach (var comet in visibleComets)
            {
                yield return SkyBodyModel.FromBody($"{comet.DisplayName} · " + AstraLang.Get("kind-comet"), comet.Body);
            }
        }

        var planets = ResolvePlanetModel(Math.Max(1, calendar.DaysPerYear), Math.Max(1.0, calendar.HoursPerDay));
        if (planets is null)
        {
            yield break;
        }

        var visiblePlanets = planets.ProjectVisiblePlanets(
            calendar.TotalDays,
            latitude,
            localSiderealAngle,
            config.StarBrightnessBias,
            visualHorizonCutoffDeg: 0.0);

        // A planet reads by whatever the observer's own book calls it. Without that book it is what
        // it looks like from the ground: a star that wanders. The catalog's name is never shown —
        // it arrives only through a book somebody already wrote.
        var journal = ConstellationBookService.ReadPlanetJournalOrEmpty(
            ConstellationBookService.FindHeldBook(api.World.Player));
        foreach (var planet in visiblePlanets)
        {
            yield return SkyBodyModel.FromBody(journal.DisplayName(planet.Id), planet.Body);
        }
    }

    /// <summary>
    /// Built on demand and kept, because a client only learns the world's <c>daysPerYear</c> when the
    /// server hands it over, and because each planet's ephemeris caches its last sample.
    /// </summary>
    /// <summary>Built on demand and kept, for the same reasons the planet model is.</summary>
    private CometRenderModel? ResolveCometModel(int daysPerYear)
    {
        if (cometCatalog is null)
        {
            return null;
        }

        if (cometModel is null || daysPerYear != cometModelDaysPerYear)
        {
            cometModel = new CometRenderModel(cometCatalog, daysPerYear);
            cometModelDaysPerYear = daysPerYear;
        }

        return cometModel;
    }

    private PlanetRenderModel? ResolvePlanetModel(int daysPerYear, double hoursPerDay)
    {
        if (planetCatalog is null)
        {
            return null;
        }

        if (planetModel is null
            || daysPerYear != planetModelDaysPerYear
            || Math.Abs(hoursPerDay - planetModelHoursPerDay) > 1e-9)
        {
            planetModel = new PlanetRenderModel(planetCatalog, daysPerYear, hoursPerDay);
            planetModelDaysPerYear = daysPerYear;
            planetModelHoursPerDay = hoursPerDay;
        }

        return planetModel;
    }

    private bool CanSightStars()
        => catalog is not null
            && (SkyStarSunMoonRenderer.ForceDaylightStars || 1.0 - SkyDaylight.Read(api) > 0.02);

    /// <summary>
    /// How far below the middle of the eyepiece the horizon stands, or null when it is outside it.
    /// </summary>
    private float? HorizonLineOffsetPixels()
    {
        var offset = SextantViewRenderer.HorizonOffsetPixels(
            SkyBodyModel.GetCameraAltitudeDeg(api.World.Player.Entity.Pos.Pitch),
            cachedProjectionMatrix![5],
            api.Render.FrameHeight);
        var radius = new SextantEyepiece(api.Render.FrameWidth, api.Render.FrameHeight).Radius;
        return Math.Abs(offset) < radius * 0.9f ? offset : null;
    }

    /// <summary>The body whose reflection stands nearest where the horizon crosses the middle of the glass.</summary>
    private SightedBody? FindTargetBody(IEnumerable<SightedBody> bodies, float horizonOffsetPixels)
    {
        var centerX = api.Render.FrameWidth / 2f;
        var centerY = (api.Render.FrameHeight / 2f) + horizonOffsetPixels;
        var pixelsPerDegree = SightingTargetPolicy.PixelsPerDegree(
            cachedProjectionMatrix![5],
            api.Render.FrameHeight);
        SightedBody? best = null;
        SightingTargetPolicy.TargetRank? bestRank = null;

        foreach (var body in bodies)
        {
            if (!TryProject(body, cachedViewMatrix!, cachedProjectionMatrix!, api.Render.FrameWidth, api.Render.FrameHeight, out var x, out var y))
            {
                continue;
            }

            var dx = x - centerX;
            var dy = y - centerY;
            var rank = SightingTargetPolicy.Rank(
                Math.Sqrt((dx * dx) + (dy * dy)),
                body.AngularRadiusDeg * pixelsPerDegree);
            if (rank is null || (bestRank is not null && rank.Value.CompareTo(bestRank.Value) >= 0))
            {
                continue;
            }

            best = body;
            bestRank = rank;
        }

        return best;
    }

    /// <summary>
    /// How finely the instrument being sighted through reads. Every consumer downstream — record
    /// truncation, detection thresholds, match tolerance, provenance — already takes this from the
    /// record, so this is the one place the ladder has to be read from the item.
    /// </summary>
    private double HeldInstrumentResolutionDeg()
        => InstrumentResolution.OfInstrument(api.World.Player.InventoryManager.ActiveHotbarSlot?.Itemstack);

    private static string FormatShade(SextantShade shade)
        => shade switch
        {
            SextantShade.Red => AstraLang.Get("shade-red"),
            SextantShade.Green => AstraLang.Get("shade-green"),
            SextantShade.Smoke => AstraLang.Get("shade-smoke"),
            SextantShade.Sun => AstraLang.Get("shade-sun"),
            _ => AstraLang.Get("shade-none")
        };

    private static string FormatGridMode(SkyGridMode mode)
        => mode switch
        {
            SkyGridMode.Equatorial => AstraLang.Get("grid-equatorial"),
            SkyGridMode.Horizontal => AstraLang.Get("grid-horizontal"),
            SkyGridMode.Both => AstraLang.Get("grid-both"),
            _ => AstraLang.Get("grid-none")
        };

    private void RenderReading(string text)
    {
        if (readingTexture is null || readingText != text)
        {
            DeleteReadingTexture();
            readingText = text;
            readingTexture = api.Gui.TextTexture.GenTextTexture(
                text,
                new CairoFont(22, GuiStyle.StandardFontName, ColorUtil.WhiteArgbDouble, ColorUtil.BlackArgbDouble),
                null);
        }

        if (readingTexture.TextureId == 0)
        {
            return;
        }

        var x = (api.Render.FrameWidth - readingTexture.Width) / 2f;
        api.Render.Render2DLoadedTexture(readingTexture, x, ReadingTopOffset, 1001f);
    }

    private void DeleteReadingTexture()
    {
        if (readingTexture is not null && readingTexture.TextureId != 0)
        {
            api.Render.GLDeleteTexture(readingTexture.TextureId);
        }

        if (readingTexture is not null)
        {
            readingTexture.TextureId = 0;
        }
    }

    private void CacheCameraMatrices()
    {
        // Bodies are measured in the mirror, so a frame looking straight ahead has nothing to say.
        if (!SextantReadingState.ShowsMirror)
        {
            return;
        }

        var view = api.Render.CameraMatrixOriginf;
        var projection = api.Render.CurrentProjectionMatrix;
        if (view is null || view.Length < 16 || projection is null || projection.Length < 16)
        {
            return;
        }

        cachedViewMatrix ??= new double[16];
        cachedProjectionMatrix ??= new double[16];
        for (var i = 0; i < 16; i++)
        {
            cachedViewMatrix[i] = view[i];
            cachedProjectionMatrix[i] = projection[i];
        }
    }

    // Shared with the star pass so the lines, the grid and the sighting reticle appear exactly where
    // the stars themselves do -- under a tree or in a doorway, but not underground.
    private bool HasOpenSkyAbovePlayer() => SkyExposure.CanSeeSky(api);

    private bool TryProject(
        SightedBody body,
        double[] viewMatrix,
        double[] projectionMatrix,
        float frameWidth,
        float frameHeight,
        out float screenX,
        out float screenY)
    {
        var (worldX, worldY, worldZ) = BuildSkyProjectionPosition(body.DirectionX, body.DirectionY, body.DirectionZ);
        return ProjectWorldToScreen(
            worldX,
            worldY,
            worldZ,
            viewMatrix,
            projectionMatrix,
            frameWidth,
            frameHeight,
            out screenX,
            out screenY);
    }

    private (double X, double Y, double Z) BuildSkyProjectionPosition(double directionX, double directionY, double directionZ)
    {
        var entity = api.World.Player.Entity;
        var y = (directionY * SkyProjectionDistance)
            + entity.LocalEyePos.Y
            - ((entity.Pos.Y - api.World.SeaLevel) / 10000.0);
        return (
            directionX * SkyProjectionDistance,
            y,
            directionZ * SkyProjectionDistance);
    }

    private static bool ProjectWorldToScreen(
        double worldX,
        double worldY,
        double worldZ,
        double[] viewMatrix,
        double[] projectionMatrix,
        float frameWidth,
        float frameHeight,
        out float screenX,
        out float screenY)
    {
        screenX = 0f;
        screenY = 0f;

        var viewX = (viewMatrix[0] * worldX) + (viewMatrix[4] * worldY) + (viewMatrix[8] * worldZ) + viewMatrix[12];
        var viewY = (viewMatrix[1] * worldX) + (viewMatrix[5] * worldY) + (viewMatrix[9] * worldZ) + viewMatrix[13];
        var viewZ = (viewMatrix[2] * worldX) + (viewMatrix[6] * worldY) + (viewMatrix[10] * worldZ) + viewMatrix[14];
        var viewW = (viewMatrix[3] * worldX) + (viewMatrix[7] * worldY) + (viewMatrix[11] * worldZ) + viewMatrix[15];

        var clipX = (projectionMatrix[0] * viewX) + (projectionMatrix[4] * viewY) + (projectionMatrix[8] * viewZ) + (projectionMatrix[12] * viewW);
        var clipY = (projectionMatrix[1] * viewX) + (projectionMatrix[5] * viewY) + (projectionMatrix[9] * viewZ) + (projectionMatrix[13] * viewW);
        var clipW = (projectionMatrix[3] * viewX) + (projectionMatrix[7] * viewY) + (projectionMatrix[11] * viewZ) + (projectionMatrix[15] * viewW);

        if (clipW <= 0.00001)
        {
            return false;
        }

        var ndcX = clipX / clipW;
        var ndcY = clipY / clipW;
        if (ndcX < -1.2 || ndcX > 1.2 || ndcY < -1.2 || ndcY > 1.2)
        {
            return false;
        }

        screenX = (float)((ndcX * 0.5 + 0.5) * frameWidth);
        screenY = (float)((1.0 - ((ndcY * 0.5) + 0.5)) * frameHeight);
        return true;
    }
}
