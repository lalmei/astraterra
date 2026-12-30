using AstraTerra.Astronomy;
using AstraTerra.Config;
using AstraTerra.Constellations;
using AstraTerra.Items;
using AstraTerra.Observation;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using AstraTerra.Infrastructure;

namespace AstraTerra.Client.Rendering;

public sealed class AstrolabePlannerRenderer : IRenderer
{
    /// <summary>Space around the dial, and between it and the words, before the interface scale.</summary>
    private const double Margin = 24.0;

    /// <summary>Kept clear for the hotbar and status bars, which the game draws over anything there.</summary>
    private const double HotbarReserve = 120.0;

    private static string TargetHelp => AstraLang.Get("astrolabe-help-target");
    private static string TimeHelp => AstraLang.Get("astrolabe-help-time");
    private static string PlateSwapHelp => AstraLang.Get("astrolabe-help-plate-swap");
    private static string PlateRecutHelp => AstraLang.Get("astrolabe-help-plate-recut");
    private static string RecutHelp => AstraLang.Get("astrolabe-help-recut");

    /// <summary>How far the player must travel before the sky clock is worth recomputing.</summary>
    private const double ClockCacheBlockSize = 32.0;

    /// <summary>
    /// The item is called a Calibrated Astrolabe, but the HUD cannot be: a freshly crafted one is
    /// not calibrated, and "Calibrated Astrolabe — no plate" is nonsense. The plain noun reads
    /// correctly in both states, and the plate line says which one this is.
    /// </summary>
    private static string InstrumentTitle => AstraLang.Get("astrolabe-title");

    private static string CalibrationHelp => AstraLang.Get("astrolabe-help-calibrate");

    private readonly ICoreClientAPI api;
    private StarCatalog catalog;
    private readonly ConstellationBookClient bookClient;
    private readonly AstrolabeConstellationTargetCache constellationTargetCache = new();
    private PlanetCatalog? planetCatalog;
    private NearBodyFace? parentPortrait;
    private NearBodyFace? drawnPortrait;
    private LoadedTexture? portraitTexture;

    public void ReplaceNearBodies(NearBodyCatalog bodies)
        => parentPortrait = bodies.Bodies.FirstOrDefault(b => b.Kind == NearBodyKind.ParentPlanet)?.Portrait;

    private CometCatalog? cometCatalog;
    private Dictionary<string, CometEntry> cometsById;
    private IReadOnlyList<AstrolabeTarget>? planetTargets;
    private IReadOnlyList<AstrolabeTarget>? cometTargets;
    private int cometTargetsDaysPerYear;
    private double cometTargetsHoursPerDay;
    private int planetTargetsDaysPerYear;
    private double planetTargetsHoursPerDay;
    private readonly AstrolabeDialRenderer dial;
    private readonly AstrolabeSkyArrowRenderer skyArrow;
    private readonly List<(TextLine Line, LoadedTexture Texture)> lines = [];
    private string? cachedClockLine;
    private long cachedClockMinute;
    private int cachedClockPositionKey;
    private bool renderingDisabledAfterFailure;

    /// <param name="planetCatalog">Null when the planet catalog failed to load. Constellations still plan.</param>
    /// <param name="cometCatalog">Null when the comet catalog failed to load. Everything else still plans.</param>
    public AstrolabePlannerRenderer(
        ICoreClientAPI api,
        StarCatalog catalog,
        ConstellationBookClient bookClient,
        PlanetCatalog? planetCatalog = null,
        CometCatalog? cometCatalog = null)
    {
        this.api = api;
        dial = new AstrolabeDialRenderer(api);
        skyArrow = new AstrolabeSkyArrowRenderer(api);
        this.catalog = catalog;
        this.bookClient = bookClient;
        this.planetCatalog = planetCatalog;
        this.cometCatalog = cometCatalog;
        cometsById = cometCatalog?.Comets.ToDictionary(comet => comet.Id, StringComparer.Ordinal)
                     ?? new Dictionary<string, CometEntry>(StringComparer.Ordinal);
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
        planetTargets = null;
        planetTargetsDaysPerYear = 0;
        planetTargetsHoursPerDay = 0;
    }

    /// <summary>See <see cref="SkyStarSunMoonRenderer.ReplaceCometCatalog"/>.</summary>
    public void ReplaceCometCatalog(CometCatalog? replacement)
    {
        cometCatalog = replacement;
        cometsById = replacement?.Comets.ToDictionary(comet => comet.Id, StringComparer.Ordinal)
                     ?? new Dictionary<string, CometEntry>(StringComparer.Ordinal);
        cometTargets = null;
        cometTargetsDaysPerYear = 0;
        cometTargetsHoursPerDay = 0;
    }

    public void OnMouseDown(MouseEvent args)
    {
        if (!IsReadingAstrolabe() || AstrolabeCalibrationState.IsCalibrating)
        {
            return;
        }

        switch (args.Button)
        {
            case EnumMouseButton.Middle:
                AstrolabeReadingState.CycleTarget(
                    GetCurrentTargets().Count,
                    api.World.Player.Entity.Controls.Sneak ? -1 : 1);
                break;
            case EnumMouseButton.Left:
                JumpToNextEvent();
                break;
            default:
                return;
        }

        // Handled either way, so a click meant for the instrument never swings it at a block.
        args.Handled = true;
    }

    public void OnRenderFrame(float deltaTime, EnumRenderStage stage)
    {
        if (renderingDisabledAfterFailure)
        {
            return;
        }

        var plate = AstrolabePlateDraft.IsOpen ? HeldPlate() : null;
        if (plate is null && !IsReadingAstrolabe())
        {
            return;
        }

        if (stage == EnumRenderStage.Opaque && plate is null)
        {
            skyArrow.CaptureCamera();
            return;
        }

        if (stage != EnumRenderStage.Ortho)
        {
            return;
        }

        try
        {
            if (plate is null)
            {
                RenderPlanner();
            }
            else
            {
                RenderPlate(plate);
            }
        }
        catch (Exception exception)
        {
            renderingDisabledAfterFailure = true;
            api.Logger.Warning("AstraTerra disabled astrolabe planning HUD after an unexpected error: {0}", exception);
        }
    }

    public void Dispose()
    {
        portraitTexture?.Dispose();
        dial.Dispose();
        skyArrow.Dispose();
        ReleaseLines();
    }

    private void RenderPlanner()
    {
        if (AstrolabeCalibrationState.IsCalibrating)
        {
            RenderCalibration();
            return;
        }

        // Every reading below is answered for the plate, not for where the player is standing. An
        // astrolabe that has never been sighted has no plate and can place nothing.
        var plateLatitude = AstrolabeCalibrationStore.ReadLatitude(
            api.World.Player.InventoryManager?.ActiveHotbarSlot?.Itemstack);
        if (plateLatitude is null)
        {
            var blank = PrepareLines(
                new TextLine($"{InstrumentTitle} — " + AstraLang.Get("astrolabe-state-no-plate"), 22),
                new TextLine(AstraLang.Get("astrolabe-no-plate-line"), 17),
                new TextLine(ReadSkyClockLine(api.World.Calendar.TotalDays), 16),
                new TextLine(CalibrationHelp, 14));
            dial.Render(blank, plateLatitudeDeg: null, engraved: 0, observerLatitudeDeg: null, map: null);
            RenderLines(blank);
            return;
        }

        // Any book of ours will do, not only one with figures drawn in it: a book holding nothing
        // but sightings of a wanderer is a model of the sky, and this instrument runs on that model.
        if (!bookClient.HasHeldJournalBook())
        {
            RenderWithoutTarget(plateLatitude.Value, ConstellationBookService.HoldWrittenBookMessage);
            return;
        }

        var targets = BuildTargets();
        if (targets.Count == 0)
        {
            RenderWithoutTarget(
                plateLatitude.Value,
                AstraLang.Get("astrolabe-nothing-to-aim"));
            return;
        }

        var calendar = api.World.Calendar;
        var hoursPerDay = Math.Max(1.0, calendar.HoursPerDay);
        var daysPerYear = Math.Max(1, calendar.DaysPerYear);
        var forecastTotalDays = calendar.TotalDays + (AstrolabeReadingState.ForecastHours / hoursPerDay);
        var position = api.World.Player.Entity.Pos;
        var latitude = plateLatitude.Value;

        // Longitude is not engraved on a plate — it only shifts what hour a star transits, not where
        // the horizon falls — so the instrument keeps reading it live wherever it is carried.
        var longitude = ObserverLongitude.ForObserver(position.X, api.World);
        var selectedIndex = AstrolabeReadingState.NormalizeTargetIndex(targets.Count);
        var selectedTarget = targets[selectedIndex];
        var awayComet = FormatAwayComet(selectedTarget, forecastTotalDays, daysPerYear);
        var reading = AstrolabeService.Read(
            targets[selectedIndex],
            latitude,
            forecastTotalDays,
            daysPerYear,
            hoursPerDay,
            longitude);

        var forecastDay = PositiveModulo((int)Math.Floor(forecastTotalDays), daysPerYear) + 1;
        var when = $"{FormatForecastOffset(AstrolabeReadingState.ForecastHours, hoursPerDay)} · "
                   + AstraLang.Get("astrolabe-day", forecastDay, daysPerYear);
        // Never add an unidentified wanderer to the book. Show its portrait only for an
        // existing journal target. The parent is a fixed reference, not a Keplerian target.
        var isPlanet = selectedTarget.Kind == AstrolabeTargetKind.Planet;
        var portrait = isPlanet
            ? planetCatalog?.Planets.FirstOrDefault(p => p.Id == selectedTarget.SourceId)?.Portrait
            : parentPortrait;
        if (portrait?.Atmosphere is { } family)
        {
            when += isPlanet ? $" · {family}" : " · " + AstraLang.Get("astrolabe-parent-family", family);
        }

        var layout = PrepareLines(
            new TextLine($"{FormatTargetName(reading.Target)} ({selectedIndex + 1}/{targets.Count})", 22),
            new TextLine(awayComet ?? AstrolabeReadingText.Position(reading), 19),
            new TextLine(awayComet is null ? AstrolabeReadingText.NextEvents(reading) : string.Empty, 17),
            new TextLine(when, 16),
            new TextLine(ReadSkyClockLine(forecastTotalDays), 16),
            new TextLine(AstrolabeCalibrationPolicy.DescribePlate(latitude, ObserverLatitude(), IsPlateWorkedOut()), 15),
            new TextLine(reading.Target.Provenance, 14),
            new TextLine(TargetHelp, 14),
            new TextLine(TimeHelp, 14),
            new TextLine(RecutHelp, 14));
        dial.Render(
            layout,
            latitude,
            engraved: 1,
            DriftedLatitude(latitude),
            StarMap(
                targets.Where(target => FormatAwayComet(target, forecastTotalDays, daysPerYear) is null).ToList(),
                awayComet is null ? selectedTarget : null,
                forecastTotalDays,
                longitude));
        RenderLines(layout);
        RenderPortrait(portrait, layout);

        // Answered from the plate like everything else here, so a plate carried too far points wrong.
        if (awayComet is null && reading.AltitudeDeg >= 0)
        {
            skyArrow.Render(reading.AzimuthDeg, reading.AltitudeDeg);
        }
    }

    /// <summary>
    /// Winds the forecast to the next time the target crosses the horizon, or to an absent comet's return.
    /// </summary>
    private void JumpToNextEvent()
    {
        var plate = AstrolabeCalibrationStore.ReadLatitude(
            api.World.Player.InventoryManager?.ActiveHotbarSlot?.Itemstack);
        var targets = GetCurrentTargets();
        if (plate is null || targets.Count == 0)
        {
            return;
        }

        var calendar = api.World.Calendar;
        var hoursPerDay = Math.Max(1.0, calendar.HoursPerDay);
        var daysPerYear = Math.Max(1, calendar.DaysPerYear);
        var forecastTotalDays = calendar.TotalDays + (AstrolabeReadingState.ForecastHours / hoursPerDay);
        var target = targets[AstrolabeReadingState.NormalizeTargetIndex(targets.Count)];
        var hours = DaysUntilReturn(target, forecastTotalDays, daysPerYear) is { } days
            ? days * hoursPerDay
            : AstrolabeService.HoursUntilNextEvent(
                target,
                plate.Value,
                forecastTotalDays,
                daysPerYear,
                hoursPerDay,
                ObserverLongitude.ForObserver(api.World.Player.Entity.Pos.X, api.World));
        if (hours is { } ahead)
        {
            AstrolabeReadingState.JumpForecast(ahead, daysPerYear * hoursPerDay);
        }
    }

    /// <summary>The plate and the sun, for when there is nothing to point at. They need no book.</summary>
    private void RenderWithoutTarget(double plateLatitude, string message)
    {
        var totalDays = api.World.Calendar.TotalDays;
        var layout = PrepareLines(
            new TextLine(InstrumentTitle, 22),
            new TextLine(message, 17),
            new TextLine(ReadSkyClockLine(totalDays), 16),
            new TextLine(AstrolabeCalibrationPolicy.DescribePlate(plateLatitude, ObserverLatitude(), IsPlateWorkedOut()), 15));
        dial.Render(
            layout,
            plateLatitude,
            engraved: 1,
            DriftedLatitude(plateLatitude),
            StarMap([], null, totalDays, ObserverLongitude.ForObserver(api.World.Player.Entity.Pos.X, api.World)));
        RenderLines(layout);
    }

    private AstrolabeStarMap StarMap(
        IReadOnlyList<AstrolabeTarget> targets,
        AstrolabeTarget? selected,
        double totalDays,
        double longitude)
    {
        var daysPerYear = Math.Max(1, api.World.Calendar.DaysPerYear);
        var hoursPerDay = Math.Max(1.0, api.World.Calendar.HoursPerDay);
        return new AstrolabeStarMap(
            targets,
            selected,
            totalDays,
            CelestialMath.GetVanillaAlignedLocalSiderealAngle(totalDays, daysPerYear, hoursPerDay, longitude),
            CelestialMath.GetVanillaAlignedSolarEquatorialCoordinates(totalDays, daysPerYear));
    }

    /// <summary>Where the observer is, once that is far enough from the plate to be worth drawing.</summary>
    private double? DriftedLatitude(double plateLatitude)
    {
        var observer = ObserverLatitude();
        return AstrolabeCalibrationPolicy.Fit(plateLatitude, observer) == AstrolabePlateFit.OnPlate ? null : observer;
    }

    private void RenderPortrait(NearBodyFace? portrait, AstrolabeDialLayout layout)
    {
        if (portrait is null || lines.Count == 0) return;
        if (!ReferenceEquals(portrait, drawnPortrait))
        {
            portraitTexture?.Dispose();
            var texture = new LoadedTexture(api) { Width = portrait.Size, Height = portrait.Size };
            api.Render.LoadOrUpdateTextureFromRgba(portrait.RgbaPixels, true, 0, ref texture);
            portraitTexture = texture;
            drawnPortrait = portrait;
        }
        // Beside the name while there is room, and otherwise off its right-hand end.
        var nameWidth = lines[0].Texture.Width;
        var x = layout.CentreX - (nameWidth * .5f) - 56;
        if (x < 0) x = layout.CentreX + (nameWidth * .5f) + 8;
        if (portraitTexture is { TextureId: not 0 })
        {
            api.Render.Render2DTexture(portraitTexture.TextureId, x, layout.TextTop - 10,
                48, 48, 1001f, new Vec4f(1, 1, 1, 1));
        }
    }

    /// <summary>
    /// What the HUD shows while the plate is being cut: how far along the sighting is, or what is
    /// stopping it. The engraving appears on the dial line by line as the sighting goes on. The sky clock stays on screen throughout, because the one thing an astrolabe
    /// can always tell you is the hour.
    /// </summary>
    private void RenderCalibration()
    {
        var obstacle = AstrolabeCalibrationState.Obstacle;
        var latitude = ObserverLatitude();
        var layout = PrepareLines(
            new TextLine($"{InstrumentTitle} — " + AstraLang.Get("astrolabe-cutting-title"), 22),
            new TextLine(obstacle ?? AstraLang.Get("astrolabe-sighting-pole-at", AstrolabeCalibrationPolicy.FormatLatitude(latitude)), 17),
            new TextLine(ReadSkyClockLine(api.World.Calendar.TotalDays), 16),
            new TextLine(obstacle is null ? AstraLang.Get("astrolabe-keep-holding") : CalibrationHelp, 14));
        dial.Render(
            layout,
            latitude,
            obstacle is null ? AstrolabeCalibrationState.Progress : 0,
            observerLatitudeDeg: null,
            map: null);
        RenderLines(layout);
    }

    /// <summary>
    /// A plate held on its own: what it says if it is cut, and otherwise the plate it would become.
    /// </summary>
    /// <remarks>
    /// Says nothing of where the player is standing. A plate is how the sky looks from a latitude, and
    /// finding out which one you are at is what the sighting is for.
    /// </remarks>
    private void RenderPlate(ItemStack plate)
    {
        var engraved = AstrolabeCalibrationStore.ReadLatitude(plate);
        var cutting = AstrolabePlateDraft.IsCutting;
        var latitude = engraved ?? AstrolabePlateDraft.LatitudeDeg;
        var where = AstrolabeCalibrationPolicy.FormatLatitude(
            latitude,
            engraved is null || AstrolabeCalibrationStore.IsWorkedOut(plate));
        var (state, help, more) = (engraved, cutting) switch
        {
            (not null, _) => (AstraLang.Get("astrolabe-plate-engraved"), PlateSwapHelp, PlateRecutHelp),
            (_, true) => (AstraLang.Get("astrolabe-plate-cutting"), AstraLang.Get("astrolabe-keep-holding"),
                AstraLang.Get("astrolabe-plate-scroll-restarts")),
            _ => (
                AstraLang.Get("astrolabe-plate-blank-preview"),
                AstraLang.Get("astrolabe-plate-scroll-help"),
                AstrolabePlateDraft.HasChisel
                    ? AstraLang.Get("astrolabe-plate-sneak-to-cut")
                    : AstraLang.Get("astrolabe-plate-needs-chisel"))
        };
        var layout = PrepareLines(
            new TextLine(AstraLang.Get("astrolabe-plate-for", where), 22),
            new TextLine(state, 17),
            new TextLine(help, 14),
            new TextLine(more, 14));

        // Never quite nothing while cutting, so the horizon stays to be seen as the latitude is turned.
        var done = engraved is null && cutting ? Math.Max(0.01, AstrolabePlateDraft.Progress) : 1;
        dial.Render(layout, latitude, done, observerLatitudeDeg: null, map: null);
        RenderLines(layout);
    }

    private ItemStack? HeldPlate()
        => api.World.Player.InventoryManager?.ActiveHotbarSlot?.Itemstack is { Collectible: ItemAstrolabePlate } plate
            ? plate
            : null;

    private bool IsPlateWorkedOut()
        => AstrolabeCalibrationStore.IsWorkedOut(api.World.Player.InventoryManager?.ActiveHotbarSlot?.Itemstack);

    /// <summary>Where the player actually is, which is only the same as the plate until they travel.</summary>
    private double ObserverLatitude()
    {
        var calendar = api.World.Calendar;
        return LatitudeMapper.MapGameLatitude(
            api.World.Player.Entity.Pos.Z,
            calendar.OnGetLatitude is null ? null : z => calendar.OnGetLatitude(z));
    }

    /// <summary>
    /// The astrolabe's other half: reading the hour off the sky. The sun altitude comes from
    /// Vintage Story so the hour lines up with the daylight the player can see, and it is sampled
    /// at the forecast time so scrolling ahead moves the clock with the stars.
    /// </summary>
    private string ReadSkyClockLine(double totalDays)
    {
        var calendar = api.World.Calendar;
        var hoursPerDay = Math.Max(1.0, calendar.HoursPerDay);
        var position = api.World.Player.Entity.Pos.XYZ;

        // Finding the next sunrise and sunset costs a few hundred sun samples, but the line only
        // changes once a world minute, and this runs every frame while the astrolabe is raised.
        // Recompute on the minute, or once the player has travelled far enough to move the sun.
        var minute = (long)Math.Floor(totalDays * hoursPerDay * 60.0);
        var positionKey = HashCode.Combine(
            (long)Math.Floor(position.X / ClockCacheBlockSize),
            (long)Math.Floor(position.Z / ClockCacheBlockSize));
        if (cachedClockLine is not null && minute == cachedClockMinute && positionKey == cachedClockPositionKey)
        {
            return cachedClockLine;
        }

        var clock = SkyClock.Read(
            totalDays,
            hoursPerDay,
            days => SunAltitudeDegAt(position, days),
            longitudeDegrees: ObserverLongitude.ForObserver(position.X, api.World));
        cachedClockLine = FormatSkyClock(clock, hoursPerDay, totalDays);
        cachedClockMinute = minute;
        cachedClockPositionKey = positionKey;
        return cachedClockLine;
    }

    private double SunAltitudeDegAt(Vec3d position, double totalDays)
    {
        var vector = api.World.Calendar.GetSunPosition(position, totalDays);
        return SkyBodyModel.FromWorldDirection(AstraLang.Get("body-sun"), vector.X, vector.Y, vector.Z)?.AltitudeDeg ?? 0.0;
    }

    private string FormatSkyClock(SkyClockReading clock, double hoursPerDay, double totalDays)
    {
        var phase = clock.Phase switch
        {
            SkyPhase.Day => AstraLang.Get("sky-phase-day"),
            SkyPhase.Dusk => AstraLang.Get("sky-phase-dusk"),
            SkyPhase.Night => AstraLang.Get("sky-phase-night"),
            SkyPhase.Dawn => AstraLang.Get("sky-phase-dawn"),
            _ => AstraLang.Get("sky-phase-unknown")
        };

        var next = clock.Phase == SkyPhase.Day
            ? clock.HoursUntilSunset is { } sunset
                ? AstraLang.Get("sky-sunset-in", sunset)
                : AstraLang.Get("sky-no-sunset")
            : clock.HoursUntilSunrise is { } sunrise
                ? AstraLang.Get("sky-sunrise-in", sunrise)
                : AstraLang.Get("sky-no-sunrise");

        var timeLine = FormatClockTime(clock.LocalTimeHours, hoursPerDay);
        var universalHours = CelestialMath.GetUniversalSolarTimeHours(totalDays, hoursPerDay);
        if (Math.Abs(clock.LocalTimeHours - universalHours) > 0.05)
        {
            timeLine += " " + AstraLang.Get("sky-clock-world", FormatClockTime(universalHours, hoursPerDay));
        }

        return AstraLang.Get("sky-clock-line", timeLine, phase, clock.SunAltitudeDeg, next);
    }

    private static string FormatClockTime(double localTimeHours, double hoursPerDay)
    {
        var wrapped = Math.Clamp(localTimeHours, 0.0, hoursPerDay);
        var hours = (int)Math.Floor(wrapped);
        var minutes = (int)Math.Floor((wrapped - hours) * 60.0);
        if (minutes >= 60)
        {
            minutes = 59;
        }

        return $"{hours:00}:{minutes:00}";
    }

    /// <summary>
    /// Labels a planet as one, and calls it whatever the held book calls it. Resolved here rather
    /// than baked into the target so swapping books renames the sky immediately.
    /// </summary>
    private string FormatTargetName(AstrolabeTarget target)
    {
        // A comet keeps its catalogued name without a book, where a planet does not. A wandering
        // star is a discovery an observer makes by watching one; a comet is an event, and the
        // catalog authors the name it arrives under.
        if (target.Kind == AstrolabeTargetKind.Comet)
        {
            return $"{target.DisplayName} · " + AstraLang.Get("kind-comet");
        }

        if (target.Kind != AstrolabeTargetKind.Planet)
        {
            return target.DisplayName;
        }

        var journal = ConstellationBookService.ReadPlanetJournalOrEmpty(
            ConstellationBookService.FindHeldBook(api.World.Player));
        return $"{journal.DisplayName(target.SourceId)} · " + AstraLang.Get("kind-planet");
    }

    private IReadOnlyList<AstrolabeTarget> GetCurrentTargets()
    {
        return bookClient.HasHeldJournalBook() ? BuildTargets() : [];
    }

    /// <summary>
    /// The recorded figures the book holds, followed by the wandering planets.
    /// </summary>
    /// <remarks>
    /// Constellations keep their existing order and position in the list, so middle click still lands
    /// where a player expects before it reaches the planets.
    /// </remarks>
    private IReadOnlyList<AstrolabeTarget> BuildTargets()
    {
        var stack = ConstellationBookService.FindHeldBook(api.World.Player);
        object? bookIdentity = stack?.Attributes?.GetString(ConstellationBookService.BookIdAttribute, null);
        bookIdentity ??= stack;
        var journalJson = stack?.Attributes?.GetString(ConstellationBookService.JournalJsonAttribute, null);
        var drawnTargets = constellationTargetCache.GetOrBuild(
            catalog,
            bookIdentity,
            journalJson,
            () => bookClient.ReadCurrentJournalOrEmpty());
        var observations = ConstellationBookService.ReadObservationLogOrEmpty(stack);
        var planetJournal = ConstellationBookService.ReadPlanetJournalOrEmpty(stack);

        return
        [
            .. drawnTargets,
            .. AstrolabeJournalTargets.KnownWanderers(ResolvePlanetTargets(), observations, planetJournal),
            .. AstrolabeJournalTargets.FromAlmanac(ResolveCometTargets())
        ];
    }

    /// <summary>
    /// Built once and kept. Each planet target owns a cached ephemeris, and the astrolabe asks about
    /// forecast times while the sky renderer asks about now — rebuilding per frame would throw the
    /// cache away and re-solve five orbits every frame the instrument is raised.
    /// </summary>
    private IReadOnlyList<AstrolabeTarget> ResolvePlanetTargets()
    {
        if (planetCatalog is null)
        {
            return [];
        }

        var daysPerYear = Math.Max(1, api.World.Calendar.DaysPerYear);
        var hoursPerDay = Math.Max(1.0, api.World.Calendar.HoursPerDay);
        if (planetTargets is null
            || daysPerYear != planetTargetsDaysPerYear
            || Math.Abs(hoursPerDay - planetTargetsHoursPerDay) > 1e-9)
        {
            planetTargets = AstrolabeService.BuildPlanetTargets(planetCatalog, daysPerYear, hoursPerDay);
            planetTargetsDaysPerYear = daysPerYear;
            planetTargetsHoursPerDay = hoursPerDay;
        }

        return planetTargets;
    }

    /// <summary>
    /// Built once and kept, like the planet targets: each comet's ephemeris caches its last sample,
    /// and rebuilding per frame would throw that away.
    /// </summary>
    private IReadOnlyList<AstrolabeTarget> ResolveCometTargets()
    {
        if (cometCatalog is null)
        {
            return [];
        }

        var daysPerYear = Math.Max(1, api.World.Calendar.DaysPerYear);
        var hoursPerDay = Math.Max(1.0, api.World.Calendar.HoursPerDay);
        if (cometTargets is null
            || daysPerYear != cometTargetsDaysPerYear
            || Math.Abs(hoursPerDay - cometTargetsHoursPerDay) > 1e-9)
        {
            cometTargets = AstrolabeService.BuildCometTargets(cometCatalog, daysPerYear, hoursPerDay);
            cometTargetsDaysPerYear = daysPerYear;
            cometTargetsHoursPerDay = hoursPerDay;
        }

        return cometTargets;
    }

    /// <summary>
    /// The line for a comet that is not here at the forecast time, or null for anything that is.
    /// </summary>
    /// <remarks>
    /// A comet away from perihelion has no position worth reporting — its authored track only covers
    /// the apparition — so reporting a compass bearing and an altitude for one would be inventing a
    /// place for it to be. What it does have is a date, and the forecast dial is already the way a
    /// player reaches other dates: scroll far enough ahead and this line gives way to a real reading.
    /// </remarks>
    private string? FormatAwayComet(AstrolabeTarget target, double forecastTotalDays, int daysPerYear)
        => DaysUntilReturn(target, forecastTotalDays, daysPerYear) is { } days
            ? AstraLang.Get("astrolabe-comet-away", FormatReturn(days, daysPerYear))
            : null;

    /// <summary>Null for a comet that is here, and for anything that is not a comet.</summary>
    private double? DaysUntilReturn(AstrolabeTarget target, double forecastTotalDays, int daysPerYear)
    {
        if (target.Kind != AstrolabeTargetKind.Comet
            || !cometsById.TryGetValue(target.SourceId, out var comet))
        {
            return null;
        }

        var days = CometApparitionSchedule.DaysUntilVisible(comet, forecastTotalDays, daysPerYear);
        return days <= 0 ? null : days;
    }

    /// <summary>
    /// A wait measured in days for anything within a couple of years, and in years past that. A
    /// comet with a seventy-five year period is thousands of days out, and no player counts those.
    /// </summary>
    private static string FormatReturn(double days, int daysPerYear)
        => days >= daysPerYear * 2
            ? AstraLang.Get("astrolabe-return-years", days / daysPerYear)
            : AstraLang.Get("astrolabe-return-days", days);

    private bool IsReadingAstrolabe()
    {
        var stack = api.World.Player.InventoryManager.ActiveHotbarSlot?.Itemstack;
        var code = stack?.Collectible?.Code;
        var isHeldAstrolabe = string.Equals(code?.Domain, "astraterra", StringComparison.OrdinalIgnoreCase)
            && string.Equals(code?.Path, "calibrated-astrolabe", StringComparison.OrdinalIgnoreCase);
        return isHeldAstrolabe &&
               (AstrolabeReadingState.IsReading || api.World.Player.Entity.Controls.RightMouseDown);
    }

    private readonly record struct TextLine(string Text, double FontSize);

    /// <summary>
    /// Sets the words, keeping every line that has not changed, and finds room for them and the dial.
    /// </summary>
    private AstrolabeDialLayout PrepareLines(params TextLine[] wanted)
    {
        var index = 0;
        foreach (var line in wanted)
        {
            if (string.IsNullOrWhiteSpace(line.Text))
            {
                continue;
            }

            if (index == lines.Count)
            {
                lines.Add((line, SetText(line)));
            }
            else if (lines[index].Line != line)
            {
                DeleteTexture(lines[index].Texture);
                lines[index] = (line, SetText(line));
            }

            index++;
        }

        while (lines.Count > index)
        {
            DeleteTexture(lines[^1].Texture);
            lines.RemoveAt(lines.Count - 1);
        }

        return AstrolabeDialLayout.Fit(
            api.Render.FrameWidth,
            api.Render.FrameHeight,
            lines.Max(line => line.Texture.Width),
            lines.Sum(line => line.Texture.Height),
            (float)GuiElement.scaled(Margin),
            (float)GuiElement.scaled(HotbarReserve));
    }

    private LoadedTexture SetText(TextLine line)
        => api.Gui.TextTexture.GenTextTexture(
            line.Text,
            new CairoFont(line.FontSize, GuiStyle.StandardFontName, ColorUtil.WhiteArgbDouble, ColorUtil.BlackArgbDouble),
            null);

    private void RenderLines(AstrolabeDialLayout layout)
    {
        var y = layout.TextTop;
        foreach (var (_, texture) in lines)
        {
            if (texture.TextureId != 0)
            {
                api.Render.Render2DLoadedTexture(texture, layout.CentreX - (texture.Width / 2f), y, 1001f);
            }

            y += texture.Height;
        }
    }

    private void ReleaseLines()
    {
        foreach (var (_, texture) in lines)
        {
            DeleteTexture(texture);
        }

        lines.Clear();
    }

    private void DeleteTexture(LoadedTexture? texture)
    {
        if (texture is null)
        {
            return;
        }

        if (texture.TextureId != 0)
        {
            try
            {
                api.Render.GLDeleteTexture(texture.TextureId);
            }
            catch (Exception exception)
            {
                api.Logger.Warning("AstraTerra could not delete astrolabe HUD texture during cleanup: {0}", exception.Message);
            }
        }

        texture.TextureId = 0;
    }

    private static string FormatForecastOffset(double forecastHours, double hoursPerDay)
    {
        if (forecastHours < 0.05)
        {
            return AstraLang.Get("forecast-now");
        }

        var days = (int)Math.Floor(forecastHours / hoursPerDay);
        var hours = forecastHours - (days * hoursPerDay);
        if (days == 0)
        {
            return AstraLang.Get("forecast-hours", hours);
        }

        return hours < 0.05
            ? AstraLang.Get("forecast-days", days)
            : AstraLang.Get("forecast-days-hours", days, hours);
    }

    private static int PositiveModulo(int value, int modulus)
    {
        var wrapped = value % modulus;
        return wrapped < 0 ? wrapped + modulus : wrapped;
    }
}
