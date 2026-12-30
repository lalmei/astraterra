using AstraTerra.Astronomy;
using AstraTerra.Blocks;
using AstraTerra.Client.Calendar;
using AstraTerra.Client.Observation;
using AstraTerra.Client.Rendering;
using AstraTerra.Client.SkyLying;
using AstraTerra.Client.Zoom;
using AstraTerra.Commands;
using AstraTerra.Config;
using AstraTerra.Constellations;
using AstraTerra.Items;
using AstraTerra.Items.Patches;
using AstraTerra.Observation;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;

namespace AstraTerra;

public sealed class AstraTerraModSystem : ModSystem
{
    private AstraTerraConfig? config;
    private StarCatalog? catalog;
    private IReadOnlyList<MeteorShowerEntry> meteorShowers = Array.Empty<MeteorShowerEntry>();
    private PlanetCatalog? planets;
    private CometCatalog? comets;
    private TelescopeZoomPatcher? telescopeZoomPatcher;
    private TelescopeScopeController? telescopeScopeController;
    private SkyLyingController? skyLyingController;
    private ICoreClientAPI? clientApi;
    private ConstellationOverlayRenderer? constellationOverlayRenderer;
    private ConstellationBookClient? constellationBookClient;
    private SkyDiscEngraveClient? skyDiscEngraveClient;
    private readonly PitKilnFiringKeepsTheDiscPatch skyDiscFiringPatch = new();
    private SkyDiscFaceHud? skyDiscFaceHud;
    private StarPlateRenderer? starPlateRenderer;
    private AstrolabePlannerRenderer? astrolabePlannerRenderer;
    private SextantReadingRenderer? sextantReadingRenderer;
    private SextantSightController? sextantSightController;
    private SextantViewRenderer? sextantViewRenderer;
    private SkyCoordinateGridRenderer? skyCoordinateGridRenderer;
    private NearBodyRenderer? nearBodyRenderer;
    private MoonDiscRenderer? moonDiscRenderer;
    private NearBodyCatalog nearBodies = NearBodyCatalog.Empty;
    private LongitudeAwareSunInstaller? clientLongitudeAwareSunInstaller;
    private LongitudeAwareSunInstaller? serverLongitudeAwareSunInstaller;
    private NearBodyLightInstaller? clientNearBodyLightInstaller;
    private NearBodyLightInstaller? serverNearBodyLightInstaller;
    private NearBodyLightSource? nearBodyLightSource;
    private double? worldObliquityDeg;

    internal void ObserveThrough(ITelescopeMount mount)
        => telescopeScopeController?.ObserveThrough(mount);

    public override void Start(ICoreAPI api)
    {
        api.Logger.Event(AstraTerraModMetadata.StartupLogMessage);
        api.RegisterItemClass("AstraTerra.Items.ItemBrassTelescope", typeof(ItemBrassTelescope));
        api.RegisterItemClass("AstraTerra.Items.ItemPrecisionTelescope", typeof(ItemPrecisionTelescope));
        api.RegisterItemClass("AstraTerra.Items.ItemClockDrive", typeof(ItemClockDrive));
        api.RegisterItemClass("AstraTerra.Items.ItemSextant", typeof(ItemSextant));
        api.RegisterItemClass("AstraTerra.Items.ItemAstrolabe", typeof(ItemAstrolabe));
        api.RegisterItemClass("AstraTerra.Items.ItemAstrolabePlate", typeof(ItemAstrolabePlate));
        api.RegisterItemClass("AstraTerra.Items.ItemSkyDisc", typeof(ItemSkyDisc));
        api.RegisterBlockClass("AstraTerra.Blocks.BlockDeepSkyTelescope", typeof(BlockDeepSkyTelescope));
        api.RegisterBlockEntityClass("AstraTerra.Blocks.BlockEntityDeepSkyTelescope", typeof(BlockEntityDeepSkyTelescope));
        api.RegisterBlockClass("AstraTerra.Blocks.BlockTelescopeTripod", typeof(BlockTelescopeTripod));
        api.RegisterBlockEntityClass("AstraTerra.Blocks.BlockEntityTelescopeTripod", typeof(BlockEntityTelescopeTripod));
        api.RegisterBlockClass("AstraTerra.Blocks.BlockSkyDiscWall", typeof(BlockSkyDiscWall));
        api.RegisterBlockEntityClass(
            "AstraTerra.Blocks.BlockEntitySkyDiscWall",
            typeof(BlockEntitySkyDiscWall));

        // Both sides: firing runs on the server, and in single player that server is this process.
        api.Logger.Event(
            "AstraTerra startup step: clay disc firing patched: kiln={0}",
            skyDiscFiringPatch.Start(api));
        api.Logger.Event("AstraTerra startup step: item class registered: AstraTerra.Items.ItemBrassTelescope");
        api.Logger.Event("AstraTerra startup step: item class registered: AstraTerra.Items.ItemPrecisionTelescope");
        api.Logger.Event("AstraTerra startup step: item class registered: AstraTerra.Items.ItemSextant");
        api.Logger.Event("AstraTerra startup step: item class registered: AstraTerra.Items.ItemAstrolabe");
        api.Logger.Event("AstraTerra startup step: item class registered: AstraTerra.Items.ItemAstrolabePlate");
        api.Logger.Event("AstraTerra startup step: item class registered: AstraTerra.Items.ItemSkyDisc");
        api.Logger.Event("AstraTerra startup step: block class registered: AstraTerra.Blocks.BlockSkyDiscWall");
    }

    public override void AssetsLoaded(ICoreAPI api)
    {
        config = AstraTerraConfigLoader.Load(api);
        if (api is ICoreClientAPI clientApi)
        {
            api.Logger.Event(
                "AstraTerra startup step: config loaded: starfieldMode={0}; skyGridMode={1}; solarSystemArt={2}; moonArt={3}; starBrightnessBias={4:0.00}; showMinimalHud={5}; showReticle={6}; debugGuideStarEmphasis={7}; debugMeteorRateMultiplier={8:0.00}; longitudeAwareSun(local)={9}; displayedClockTime={10}",
                config.StarfieldMode,
                config.SkyGridMode,
                config.SolarSystemArt,
                config.MoonArt,
                config.StarBrightnessBias,
                config.ShowMinimalHud,
                config.ShowReticle,
                config.DebugGuideStarEmphasisDefault,
                config.DebugMeteorRateMultiplier,
                config.LongitudeAwareSun,
                config.DisplayedClockTime);
        }
        else
        {
            api.Logger.Event(
                "AstraTerra startup step: config loaded: longitudeAwareSun={0}",
                config.LongitudeAwareSun);
        }

        try
        {
            catalog = StarCatalogLoader.Load(
                api,
                "astraterra:data/star-catalog.v1.json",
                "astraterra:data/guide-stars.v1.json",
                "astraterra:data/sky-cultures.v1.json",
                "astraterra:data/deep-sky.v1.json");
            // The sky a found disc's maker is allowed to have engraved from. Set on both sides at
            // asset time, because the item that fills a disc in has no other way to reach a catalog.
            FoundSkyDisc.Install(catalog);
            api.Logger.Event(
                "AstraTerra startup step: astronomy catalog loaded: stars={0}; guideGroups={1}; skyCultures={2}; deepSkyObjects={3}",
                catalog.Stars.Count,
                catalog.GuideGroups.Count,
                catalog.SkyCultures.Count,
                catalog.DeepSkyObjects.Count);
        }
        catch (Exception exception)
        {
            api.Logger.Error("AstraTerra astronomy disabled: {0}", exception);
            if (api is ICoreClientAPI errorClientApi)
            {
                errorClientApi.TriggerIngameError(this, "astraterra:initfailed", "AstraTerra disabled astronomy due to asset or init failure.");
            }
        }

        try
        {
            meteorShowers = MeteorShowerCatalogLoader.Load(api);
            api.Logger.Event(
                "AstraTerra startup step: meteor shower catalog loaded: showers={0}",
                meteorShowers.Count);
        }
        catch (Exception exception)
        {
            meteorShowers = Array.Empty<MeteorShowerEntry>();
            api.Logger.Warning("AstraTerra meteor showers disabled: {0}", exception);
        }

        try
        {
            planets = PlanetCatalogLoader.Load(api);
            api.Logger.Event(
                "AstraTerra startup step: planet catalog loaded: planets={0}",
                planets.Planets.Count);
        }
        catch (Exception exception)
        {
            planets = null;
            api.Logger.Warning("AstraTerra planets disabled: {0}", exception);
        }

        try
        {
            comets = CometCatalogLoader.Load(api);
            api.Logger.Event(
                "AstraTerra startup step: comet catalog loaded: comets={0}",
                comets.Comets.Count);
        }
        catch (Exception exception)
        {
            comets = null;
            api.Logger.Warning("AstraTerra comets disabled: {0}", exception);
        }
    }

    public override void AssetsFinalize(ICoreAPI api)
    {
        base.AssetsFinalize(api);

        // Belt and braces with assets/astraterra/patches/book-normal-offhand.json: if that patch is
        // ever lost -- another mod rewriting the book item type, say -- the off-hand slot silently
        // stops accepting journals and every held-book feature goes quiet.
        var offhandBooks = BookOffhandStorage.Apply(api);
        api.Logger.Event("AstraTerra startup step: journal books allowed in the off-hand: items={0}", offhandBooks);
        ConstellationPreparedBooks.RegisterCreativeStacks(api, catalog, planets);
    }

    public override void StartClientSide(ICoreClientAPI api)
    {
        config ??= AstraTerraConfigLoader.Load(api);
        clientLongitudeAwareSunInstaller = LongitudeAwareSunInstaller.StartClient(api, config.ApplyServerCalendarDisplay);
        clientLongitudeAwareSunInstaller.OnDefaultSunShape = config.ApplyServerSunShape;
        SunShapePatch.Api = api;
        SunShapePatch.Shape = config.GetSunShape;
        clientLongitudeAwareSunInstaller.SetWorldTilt(worldObliquityDeg);
        clientNearBodyLightInstaller = NearBodyLightInstaller.StartClient(
            api,
            () => clientLongitudeAwareSunInstaller?.SolarRevision ?? 0L,
            () => clientLongitudeAwareSunInstaller?.CurrentSolarDelegate);
        clientNearBodyLightInstaller.SetSource(nearBodyLightSource);

        // Planetshine through the weather: read on the main thread twice a second, applied by the
        // lighting patch on whatever thread asks.
        api.Event.RegisterGameTickListener(
            _ =>
            {
                if (clientNearBodyLightInstaller?.Controller is { } light)
                {
                    var air = SkyAirReader.Read(api);
                    light.SetPlanetshineWeatherShare(SkyWeather.PlanetshineWeatherShare(air.CloudDensity, air.FogRatio, air.WeatherFog));
                }
            },
            500);
        SkyStarSunMoonRenderer.Reset();
        AstrolabeReadingState.Reset();
        AstrolabeCalibrationState.Reset();
        AstrolabePlateDraft.Reset();
        SextantReadingState.Reset();
        SunGlarePolicy.Reset();
        SkyAtmospherePolicy.Reset();
        SkyDiscReadingState.Reset();
        StarPlateState.Reset();
        SkyDiscMeshes.Reset();
        AstrolabeMeshes.Reset();
        SkyLyingState.Reset();
        clientApi = api;
        skyLyingController = new SkyLyingController();
        skyLyingController.Start(api);
        api.Logger.Event("AstraTerra startup step: lie-down pose registered: hotkey={0}", SkyLyingController.HotkeyCode);
        telescopeScopeController = new TelescopeScopeController();
        telescopeScopeController.Start(api);
        // Both live behind the one Harmony instance below, so the calendar hooks have to know their
        // config before anything is patched.
        VanillaCalendarHooks.Initialize(api, config);
        telescopeZoomPatcher = new TelescopeZoomPatcher();
        telescopeZoomPatcher.Start(api);
        api.Logger.Event(
            "AstraTerra startup step: telescope zoom patched; vanilla calendar display={0}",
            config.CalendarDisplay);
        api.Event.MouseWheelMove += OnMouseWheelMove;
        api.Logger.Event("AstraTerra startup step: observation input registered: mouseWheelZoom=true");
        var store = new ConstellationJournalStore(api.GetOrCreateDataPath("AstraTerra"));
        var worldIdentifier = api.World.SavegameIdentifier;
        var legacyJournal = store.LoadUnmigrated(worldIdentifier);
        api.Logger.Event(
            "AstraTerra startup step: legacy constellation journal loaded: world={0}; records={1}; migrated={2}",
            worldIdentifier,
            legacyJournal.Constellations.Count,
            store.IsMigrated(worldIdentifier));
        constellationBookClient = new ConstellationBookClient(api, legacyJournal, () => store.MarkMigrated(worldIdentifier));
        constellationBookClient.Register();
        new StarsClientCommands(
            journal => new StarsCommandService(
                journal,
                catalog: catalog,
                latitudeProvider: () => LatitudeMapper.MapGameLatitude(
                    api.World.Player.Entity.Pos.Z,
                    api.World.Calendar.OnGetLatitude is null ? null : z => api.World.Calendar.OnGetLatitude(z)),
                latitudeWrapCycleProvider: () => LatitudeMapper.GetWorldLatitudeWrapCycle(api.World.Player.Entity.Pos.Z, api.World.DefaultSpawnPosition.Z),
                siderealAngleProvider: () =>
                {
                    var calendar = api.World.Calendar;
                    var position = api.World.Player.Entity.Pos;
                    var longitude = ObserverLongitude.ForObserver(position.X, api.World);
                    return CelestialMath.GetVanillaAlignedLocalSiderealAngle(
                        calendar.TotalDays,
                        Math.Max(1, calendar.DaysPerYear),
                        Math.Max(1.0, calendar.HoursPerDay),
                        longitude);
                },
                dayOfYearProvider: () => api.World.Calendar.DayOfYear,
                daysPerYearProvider: () => Math.Max(1, api.World.Calendar.DaysPerYear)),
            constellationBookClient,
            config,
            comets,
            planets).Register(api);
        api.Logger.Event("AstraTerra startup step: client commands registered: .stars list/info/build/connect/name/select/delete/comets/debug/daylight-stars/starfield/sky-grid/calendar/render");

        // First of AstraTerra's renderers, and the only one that measures rather than draws: it
        // opens the frame every other pass reports its cost into.
        api.Event.RegisterRenderer(new FrameCostRenderer(api), EnumRenderStage.Before, "AstraTerraFrameCost");

        skyCoordinateGridRenderer = new SkyCoordinateGridRenderer(api, config);
        api.Event.RegisterRenderer(new MeasuredRenderer(skyCoordinateGridRenderer, "AstraTerraSkyCoordinateGrid"), EnumRenderStage.Opaque, "AstraTerraSkyCoordinateGrid");

        // Near bodies need no star catalog: a world whose sky is dominated by the planet it orbits
        // should show that planet whether or not the starfield loaded.
        nearBodyRenderer = new NearBodyRenderer(api);
        nearBodyRenderer.Apply(nearBodies);
        api.Event.RegisterRenderer(new MeasuredRenderer(nearBodyRenderer, "AstraTerraNearBodies"), EnumRenderStage.Opaque, "AstraTerraNearBodies");

        // The moon needs no star catalog either: it lights AstraTerra's surface portrait from what
        // Vintage Story's own calendar already says. Registered after the near bodies so
        // that a moon world, which has no moon, wins the argument over the vanilla disc.
        moonDiscRenderer = new MoonDiscRenderer(api, config);
        api.Event.RegisterRenderer(new MeasuredRenderer(moonDiscRenderer, "AstraTerraMoonDisc"), EnumRenderStage.Opaque, "AstraTerraMoonDisc");

        // Sun and moon sighting reads Vintage Story directly and needs nothing from the star
        // catalog, so the sextant is registered before the catalog gate and keeps working without it.
        // The solar band needs no catalog. A figure on the same disc does: its stored star ids are
        // projected onto the face when a catalog is available, and the rest of the instrument keeps
        // working if astronomy failed to load.
        SkyDiscMeshes.Install(api, catalog);
        AstrolabeMeshes.Install(api);
        api.Event.RegisterRenderer(new MeasuredRenderer(new SkyDiscRenderer(api), "AstraTerraSkyDisc"), EnumRenderStage.Ortho, "AstraTerraSkyDisc");

        // Held open for the session: it draws nothing until a disc is raised, and it has to be an
        // open dialog to be drawn at all.
        skyDiscFaceHud = new SkyDiscFaceHud(api);
        skyDiscFaceHud.TryOpen();

        // Registered before the catalog gate below: a journal's plates are its owner's own drawing,
        // and a book whose stars this install cannot place still deserves to say what it holds.
        starPlateRenderer = new StarPlateRenderer(api, constellationBookClient, catalog);
        api.Event.RegisterRenderer(
            new MeasuredRenderer(starPlateRenderer, "AstraTerraStarPlate"),
            EnumRenderStage.Ortho,
            "AstraTerraStarPlate");
        api.Input.RegisterHotKey(
            StarPlateState.HotkeyCode,
            Lang.Get("astraterra:hotkey-starplate"),
            StarPlateState.DefaultKey,
            HotkeyType.CharacterControls);
        api.Input.SetHotKeyHandler(StarPlateState.HotkeyCode, _ => ToggleStarPlate());
        api.Logger.Event(
            "AstraTerra startup step: star plates registered: hotkey={0}",
            StarPlateState.HotkeyCode);

        skyDiscEngraveClient = new SkyDiscEngraveClient(api);
        skyDiscEngraveClient.Register();
        AstrolabePlateNetwork.RegisterClient(api);

        sextantSightController = new SextantSightController(api);
        sextantViewRenderer = new SextantViewRenderer(api);
        api.Event.RegisterRenderer(sextantViewRenderer, EnumRenderStage.Opaque, "AstraTerraSextantLens");
        api.Event.RegisterRenderer(new MeasuredRenderer(sextantViewRenderer, "AstraTerraSextantCapture"), EnumRenderStage.AfterBlit, "AstraTerraSextantCapture");
        api.Event.RegisterRenderer(new MeasuredRenderer(sextantViewRenderer, "AstraTerraSextantView"), EnumRenderStage.Ortho, "AstraTerraSextantView");
        sextantReadingRenderer = new SextantReadingRenderer(api, config, catalog, planets, comets, constellationBookClient, nearBodies);
        api.Event.RegisterRenderer(new MeasuredRenderer(sextantReadingRenderer, "AstraTerraSextantMatrixCapture"), EnumRenderStage.Opaque, "AstraTerraSextantMatrixCapture");
        api.Event.RegisterRenderer(new MeasuredRenderer(sextantReadingRenderer, "AstraTerraSextantReading"), EnumRenderStage.Ortho, "AstraTerraSextantReading");
        api.Event.MouseDown += sextantReadingRenderer.OnMouseDown;

        // The sun needs no star catalog, so the dazzle and the smoked-glass shade are registered
        // before the catalog gate, alongside the sextant.
        var sunGlareRenderer = new SunGlareRenderer(
            api,
            (x, z) => clientNearBodyLightInstaller?.Controller is { IsActive: true } light
                ? light.IlluminationAt(api.World.Calendar, x, z).SolarObscuration
                : 0.0);
        api.Event.RegisterRenderer(new MeasuredRenderer(sunGlareRenderer, "AstraTerraSunGlareMatrixCapture"), EnumRenderStage.Opaque, "AstraTerraSunGlareMatrixCapture");
        api.Event.RegisterRenderer(new MeasuredRenderer(sunGlareRenderer, "AstraTerraSunGlare"), EnumRenderStage.Ortho, "AstraTerraSunGlare");
        api.Event.RegisterRenderer(new MeasuredRenderer(new SunFilterShadeRenderer(api), "AstraTerraSunFilterShade"), EnumRenderStage.Ortho, "AstraTerraSunFilterShade");

        if (catalog is null)
        {
            api.Logger.Event("AstraTerra startup step: client renderers skipped: catalog-dependent astronomy renderers were not registered; sky coordinate grid and sun/moon sextant sighting remain available");
            return;
        }

        SkyStarSunMoonRenderer.Initialize(api, config, catalog, meteorShowers, planets, comets);
        constellationOverlayRenderer = new ConstellationOverlayRenderer(api, config, catalog, constellationBookClient, skyDiscEngraveClient);
        api.Event.RegisterRenderer(new MeasuredRenderer(constellationOverlayRenderer, "AstraTerraOverlayMatrixCapture"), EnumRenderStage.Opaque, "AstraTerraOverlayMatrixCapture");
        api.Event.RegisterRenderer(new MeasuredRenderer(constellationOverlayRenderer, "AstraTerraOverlay"), EnumRenderStage.Ortho, "AstraTerraOverlay");
        api.Event.MouseDown += constellationOverlayRenderer.OnMouseDown;
        api.Event.MouseMove += constellationOverlayRenderer.OnMouseMove;
        api.Event.MouseUp += constellationOverlayRenderer.OnMouseUp;
        var telescope = new TelescopeScopeRenderer(api);
        nearBodyRenderer.Telescope = telescope;
        api.Event.RegisterRenderer(new MeasuredRenderer(telescope, "AstraTerraTelescopeScope"), EnumRenderStage.Ortho, "AstraTerraTelescopeScope");
        astrolabePlannerRenderer = new AstrolabePlannerRenderer(api, catalog, constellationBookClient, planets, comets);
        astrolabePlannerRenderer.ReplaceNearBodies(nearBodies);
        api.Event.RegisterRenderer(new MeasuredRenderer(astrolabePlannerRenderer, "AstraTerraAstrolabeMatrixCapture"), EnumRenderStage.Opaque, "AstraTerraAstrolabeMatrixCapture");
        api.Event.RegisterRenderer(new MeasuredRenderer(astrolabePlannerRenderer, "AstraTerraAstrolabePlanner"), EnumRenderStage.Ortho, "AstraTerraAstrolabePlanner");
        api.Event.MouseDown += astrolabePlannerRenderer.OnMouseDown;
        api.Logger.Event(
            "AstraTerra startup step: client renderers registered: skyPatch=SystemRenderSunMoon.OnRenderFrame3D; skyGrid=AstraTerraSkyCoordinateGrid; overlay=AstraTerraOverlayMatrixCapture+AstraTerraOverlay; telescopeScope=AstraTerraTelescopeScope; sextant=AstraTerraSextantMatrixCapture+AstraTerraSextantReading; astrolabe=AstraTerraAstrolabeMatrixCapture+AstraTerraAstrolabePlanner; stars={0}; guideGroups={1}; skyCultures={2}; deepSkyObjects={3}; meteorShowers={4}; planets={5}; comets={6}",
            catalog.Stars.Count,
            catalog.GuideGroups.Count,
            catalog.SkyCultures.Count,
            catalog.DeepSkyObjects.Count,
            meteorShowers.Count,
            planets?.Planets.Count ?? 0,
            comets?.Comets.Count ?? 0);
    }

    /// <summary>
    /// Replaces the star catalog for the rest of the session, for mods that author a starfield from
    /// the world seed instead of shipping it as an asset.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The asset catalog is loaded in <c>AssetsLoaded</c>, well before a client knows which world it
    /// is joining, so a procedural sky cannot be supplied that early. Such a mod lets the shipped
    /// catalog load, then calls this once the server has told it what this save's sky is.
    /// </para>
    /// <para>
    /// Constellations are stored as edges between <c>Hip</c> ids, so a caller that swaps the catalog
    /// owns the stability of those ids: the same world has to keep numbering the same stars, or
    /// every figure a player has recorded will point somewhere else.
    /// </para>
    /// </remarks>
    /// <returns>False when astronomy is disabled because no catalog loaded at startup.</returns>
    public bool ReplaceStarCatalog(StarCatalog replacement)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        if (catalog is null)
        {
            return false;
        }

        catalog = replacement;
        SkyStarSunMoonRenderer.ReplaceCatalog(replacement);
        SkyDiscMeshes.Active?.ReplaceCatalog(replacement);
        constellationOverlayRenderer?.ReplaceCatalog(replacement);
        astrolabePlannerRenderer?.ReplaceCatalog(replacement);
        sextantReadingRenderer?.ReplaceCatalog(replacement);
        return true;
    }

    /// <summary>
    /// Replaces the planets, or passes null for a sky that has none.
    /// </summary>
    /// <remarks>
    /// The shipped planets are this solar system's, with orbits authored against it, so a mod that
    /// moves the world elsewhere has to either supply its own or say there are none. Passing null
    /// takes the same path as a planet catalog that failed to load, which every consumer already
    /// handles by leaving planets out.
    /// </remarks>
    public void ReplacePlanetCatalog(PlanetCatalog? replacement)
    {
        planets = replacement;
        SkyStarSunMoonRenderer.ReplacePlanetCatalog(replacement);
        astrolabePlannerRenderer?.ReplacePlanetCatalog(replacement);
        sextantReadingRenderer?.ReplacePlanetCatalog(replacement);
    }

    /// <summary>Replaces the comets, or passes null for a sky that has none.</summary>
    public void ReplaceCometCatalog(CometCatalog? replacement)
    {
        comets = replacement;
        SkyStarSunMoonRenderer.ReplaceCometCatalog(replacement);
        astrolabePlannerRenderer?.ReplaceCometCatalog(replacement);
        sextantReadingRenderer?.ReplaceCometCatalog(replacement);
    }

    /// <summary>
    /// Replaces the meteor showers; an empty list is a sky with none.
    /// </summary>
    /// <remarks>
    /// The shipped showers are named for the constellations their radiants sit in, so they depend on
    /// a sky culture as well as on the debris streams of the shipped comets. Under a replaced sky
    /// both of those are gone, and a radiant named for a figure nobody can point to reads as a bug.
    /// </remarks>
    public void ReplaceMeteorShowers(IReadOnlyList<MeteorShowerEntry> replacement)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        meteorShowers = replacement;
        SkyStarSunMoonRenderer.ReplaceMeteorShowers(replacement);
    }

    /// <summary>
    /// Replaces the bodies near enough to show a disc -- the planet a moon world orbits, and the
    /// moons that share that orbit -- or passes an empty catalog for an ordinary sky.
    /// </summary>
    /// <remarks>
    /// Vintage Story draws one moon of its own. A world that is itself a moon has none, so the
    /// catalog can ask for that moon to stand down rather than hang beside a parent planet it has
    /// nothing to do with. Only the drawing stops here: the phase the calendar reports and the
    /// length of the day are untouched. The light is a separate question, answered separately by
    /// <see cref="SetNearBodyLightSource"/>, because on a locked moon the giant is bright enough
    /// that leaving it out of the ground's light would be its own kind of wrong.
    /// </remarks>
    public void ReplaceNearBodies(NearBodyCatalog? replacement)
    {
        nearBodies = replacement ?? NearBodyCatalog.Empty;
        nearBodyRenderer?.Apply(nearBodies);
        astrolabePlannerRenderer?.ReplaceNearBodies(nearBodies);
        sextantReadingRenderer?.ReplaceNearBodies(nearBodies);
    }

    /// <summary>
    /// Sets the parent giant that lights this world, or clears it for a world without one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Separate from <see cref="ReplaceNearBodies"/>, and separate on purpose. That catalog carries
    /// a painted face per body, which is a client's business; this is four numbers, and the server
    /// needs them, because what lights the ground is what decides whether things spawn on it. A
    /// generator therefore hands the catalog to the client and this to both sides.
    /// </para>
    /// <para>
    /// Held here as well as passed on, so a generator that publishes before a side has started up
    /// is not lost: whichever installer starts later picks the stored source up.
    /// </para>
    /// </remarks>
    public void SetNearBodyLightSource(NearBodyLightSource? source)
    {
        nearBodyLightSource = source;
        clientNearBodyLightInstaller?.SetSource(source);
        serverNearBodyLightInstaller?.SetSource(source);
    }

    /// <summary>
    /// Sets this world's axial tilt in degrees, or clears it with null to keep Earth's.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A tidally locked moon's tilt is its parent giant's, because the moon is locked to the giant
    /// and orbits in its equatorial plane. That one number decides how strong the world's seasons
    /// are, how far the sun swings along the horizon over a year -- which is what the bronze disc
    /// measures -- and, with the giant sitting on the moon's own equator, how often the giant walks
    /// across the sun. A moon of an upright giant is eclipsed nearly every day, the way Io is by
    /// Jupiter; a moon of a tipped one gets two eclipse seasons a year, the way Titan does.
    /// </para>
    /// <para>
    /// It reaches the world through the solar delegate, so the sun a player watches, the sun the
    /// ground is lit by and the sun an instrument computes are all the same sun. Held here as well
    /// as passed on, the same way the near-body light source is, so a generator that publishes
    /// before a side has started up is not lost. The server's <c>GeneratedWorldTilt</c> setting can
    /// refuse it, and that refusal is sent to clients.
    /// </para>
    /// </remarks>
    public void SetWorldObliquity(double? obliquityDeg)
    {
        worldObliquityDeg = obliquityDeg;
        clientLongitudeAwareSunInstaller?.SetWorldTilt(obliquityDeg);
        serverLongitudeAwareSunInstaller?.SetWorldTilt(obliquityDeg);
    }

    public override void StartServerSide(ICoreServerAPI api)
    {
        config ??= AstraTerraConfigLoader.Load(api);
        serverLongitudeAwareSunInstaller = LongitudeAwareSunInstaller.StartServer(
            api,
            config.LongitudeAwareSun,
            config.GeneratedWorldTilt,
            config.ServerDefaultCalendarDisplay,
            config.ServerLocksCalendarDisplay);
        serverLongitudeAwareSunInstaller.SetWorldTilt(worldObliquityDeg);
        serverLongitudeAwareSunInstaller.SetSunGlare(config.ServerSunGlare);
        serverLongitudeAwareSunInstaller.SetDefaultSunShape(config.ServerDefaultSunShape);
        serverLongitudeAwareSunInstaller.SetSkyAtmosphere(config.ServerSkyAtmosphere);
        serverNearBodyLightInstaller = NearBodyLightInstaller.StartServer(
            api,
            config.NearBodyLighting,
            () => serverLongitudeAwareSunInstaller?.SunFollowsLongitude ?? false,
            () => serverLongitudeAwareSunInstaller?.SolarRevision ?? 0L,
            () => serverLongitudeAwareSunInstaller?.CurrentSolarDelegate);
        serverNearBodyLightInstaller.SetSource(nearBodyLightSource);
        new ConstellationBookServer(() => catalog).Register(api);
        new SkyDiscEngraveServer().Register(api);
        AstrolabePlateNetwork.RegisterServer(api);
        new StarsServerCommands(() => catalog, () => planets).Register(api);
        api.Logger.Event("AstraTerra startup step: server commands registered: /stars debug/goto-lat/give-catalog/give-zodiac");
    }

    /// <remarks>
    /// A mod system is disposed once per side, and in singleplayer both sides live in the one
    /// process, so anything held in a static is shared between them. The server's mod loader is
    /// disposed first, on the server thread, which has no GL context: a static holding uploaded
    /// meshes or textures must therefore never be released from the unguarded half of this method.
    /// Doing so reaches glDeleteBuffers through a null dispatch and takes the process down with a
    /// segfault rather than a managed exception -- no crash log, and the world save that was still
    /// to come never happens. Everything needing a GL context goes below the client guard, where
    /// the client's own disposal runs it on the render thread; everything above it is state the
    /// server holds too and has to let go of.
    /// </remarks>
    public override void Dispose()
    {
        telescopeZoomPatcher?.Stop();
        skyDiscFiringPatch.Stop();
        FoundSkyDisc.Reset();
        clientLongitudeAwareSunInstaller?.Dispose();
        config?.ApplyServerCalendarDisplay(null, locked: false);
        config?.ApplyServerSunShape(null);
        SunShapePatch.Reset();
        serverLongitudeAwareSunInstaller?.Dispose();
        clientNearBodyLightInstaller?.Dispose();
        serverNearBodyLightInstaller?.Dispose();
        VanillaCalendarHooks.Reset();
        telescopeScopeController?.Stop();
        sextantSightController?.Stop();
        skyLyingController?.Stop();
        AstrolabeReadingState.Reset();
        AstrolabeCalibrationState.Reset();
        AstrolabePlateDraft.Reset();
        SextantReadingState.Reset();
        SunGlarePolicy.Reset();
        SkyAtmospherePolicy.Reset();
        SkyDiscReadingState.Reset();
        StarPlateState.Reset();
        SkyLyingState.Reset();
        if (clientApi is null)
        {
            return;
        }

        SkyStarSunMoonRenderer.Reset();
        skyDiscFaceHud?.TryClose();
        skyCoordinateGridRenderer?.Dispose();
        sextantViewRenderer?.Dispose();
        nearBodyRenderer?.Dispose();
        moonDiscRenderer?.Dispose();
        if (constellationOverlayRenderer is not null)
        {
            clientApi.Event.MouseDown -= constellationOverlayRenderer.OnMouseDown;
            clientApi.Event.MouseMove -= constellationOverlayRenderer.OnMouseMove;
            clientApi.Event.MouseUp -= constellationOverlayRenderer.OnMouseUp;
        }

        clientApi.Event.MouseWheelMove -= OnMouseWheelMove;
        if (astrolabePlannerRenderer is not null)
        {
            clientApi.Event.MouseDown -= astrolabePlannerRenderer.OnMouseDown;
        }

        if (sextantReadingRenderer is not null)
        {
            clientApi.Event.MouseDown -= sextantReadingRenderer.OnMouseDown;
        }
    }

    /// <summary>
    /// Opens the held journal at its plates, or shuts it again.
    /// </summary>
    /// <remarks>
    /// A book you are not holding cannot be opened, and saying so is better than a key that appears
    /// to do nothing. Shutting works whatever is in hand, so a plate can never be left hanging.
    /// </remarks>
    private bool ToggleStarPlate()
    {
        if (StarPlateState.IsOpen)
        {
            StarPlateState.Close();
            return true;
        }

        if (constellationBookClient?.HasHeldJournalBook() != true)
        {
            clientApi?.ShowChatMessage(ConstellationBookService.HoldWrittenBookMessage);
            return false;
        }

        StarPlateState.Open();
        return true;
    }

    private void OnMouseWheelMove(MouseWheelEventArgs args)
    {
        var scrollUp = VintageStoryClientCompatibility.MouseWheelDelta(args) > 0;
        if (TelescopeScopeState.IsScoped)
        {
            TelescopeScopeState.ScrollZoom(scrollUp ? 1 : -1);
            args.SetHandled(true);
            return;
        }

        // The drum is the sextant's fine adjustment: turning it up opens the arm.
        if (SextantReadingState.IsSighting)
        {
            SextantReadingState.MoveArm(SextantReadingState.Sight.TurnDrum(
                scrollUp ? 1 : -1,
                SextantReadingState.Optics.DrumStepDeg));
            args.SetHandled(true);
            return;
        }

        // An open book is paged through, not zoomed: the wheel turns one plate at a time.
        if (StarPlateState.IsOpen && starPlateRenderer is not null)
        {
            StarPlateState.TurnPage(scrollUp ? -1 : 1, starPlateRenderer.CurrentPageCount());
            args.SetHandled(true);
            return;
        }

        // A disc is turned in the hand, not zoomed or wound forward: the wheel spins it about its
        // own face so a mark can be brought round to where its owner is looking.
        if (SkyDiscReadingState.IsReading)
        {
            SkyDiscReadingState.Turn(scrollUp ? 1 : -1);
            args.SetHandled(true);
            return;
        }

        // Choosing the latitude of a blank. Up is north, and a change starts any cut again.
        if (AstrolabePlateDraft.IsOpen && clientApi?.World.Player.Entity is { } engraver)
        {
            var degrees = engraver.Controls.Sneak ? 10 : 1;
            if (AstrolabePlateDraft.Turn(scrollUp ? degrees : -degrees))
            {
                AstrolabePlateCutting.Restart(engraver.Attributes);
            }

            args.SetHandled(true);
            return;
        }

        if (!AstrolabeReadingState.IsReading || clientApi is null)
        {
            return;
        }

        var calendar = clientApi.World.Calendar;
        var hoursPerDay = Math.Max(1.0, calendar.HoursPerDay);
        var stepHours = clientApi.World.Player.Entity.Controls.Sneak
            ? hoursPerDay * 7.0
            : 1.0;
        AstrolabeReadingState.AdjustForecastHours(
            scrollUp ? stepHours : -stepHours,
            Math.Max(1, calendar.DaysPerYear) * hoursPerDay);
        args.SetHandled(true);
    }
}
