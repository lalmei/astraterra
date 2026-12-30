using System.Diagnostics;
using System.Reflection;
using AstraTerra.Astronomy;
using AstraTerra.Config;
using AstraTerra.Constellations;
using AstraTerra.Observation;
using HarmonyLib;
using OpenTK.Mathematics;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.Client.NoObf;

namespace AstraTerra.Client.Rendering;

[HarmonyPatch(typeof(SystemRenderSunMoon), nameof(SystemRenderSunMoon.OnRenderFrame3D))]
public static class SkyStarSunMoonRenderer
{
    /// <summary>
    /// Naked-eye sprites. The rays are scintillation — air, not optics — which is why they belong to
    /// the eye and not to the scoped view.
    /// </summary>
    public const string StarTexturePath = "astraterra:environment/star-rays-12-smooth";
    public const string FaintStarTexturePath = "astraterra:environment/star-dog-crisp";

    /// <summary>
    /// Scoped sprites. A telescope steadies the air out of the image, so the rays go: a star
    /// collapses to an Airy disc, a bright core inside one faint diffraction ring, and a fainter star
    /// to a plain point too dim to show a ring at all.
    /// </summary>
    public const string TelescopeStarTexturePath = "astraterra:environment/star-log-ring";
    public const string TelescopeFaintStarTexturePath = "astraterra:environment/star-derivative-cross";

    /// <summary>
    /// A planet is the one thing a telescope actually resolves. Stars stay points at any
    /// magnification because they are too far away to show a disc; a planet is near enough to open
    /// into one, which is the whole reason an observer bothers to point a scope at it.
    /// </summary>
    public const string TelescopePlanetTexturePath = "astraterra:environment/star-gaussian-soft";

    /// <summary>
    /// A single white pixel, tinted per vertex. Shared by everything the sky draws as a shape rather
    /// than as a sprite: constellation ribbons and meteor streaks.
    /// </summary>
    private const string SkyMarkTexturePath = "astraterra:environment/star-pixel";

    /// <summary>The galaxy's own glow, wrapped over the sky in galactic coordinates.</summary>
    /// <remarks>
    /// A JPEG because it is Gaia's sky (tools/skysurvey), and resolved stars barely compress
    /// losslessly: the same 4k map is 16 MiB as a PNG and under 4 MiB as a JPEG.
    /// </remarks>
    public const string MilkyWayTexturePath = "astraterra:environment/milky-way.jpg";
    private static readonly FieldInfo? QuadModelRefField = FindField("quadModelRef", "quadModel");
    private static readonly FieldInfo? ImageSizeField = typeof(SystemRenderSunMoon).GetField("ImageSize", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
    private const double MinimumSkyRenderDarkness = 0.10;
    private const float MinimumStarAlpha = 0.035f;
    private const float SkyDistance = 40.0f;

    // Outside every other sky object. Additive blending makes draw order irrelevant to the picture,
    // but the band is the background the rest of the sky stands in front of, and putting it there in
    // the geometry too means nothing has to be remembered about the order it is drawn in.
    private const float MilkyWaySkyDistance = 40.6f;
    private const float MeteorSkyDistance = 39.8f;
    private const float StarAngularSizePerPixelDeg = 0.06f;

    private const float StarGlowMaxAlpha = 0.35f;

    /// <summary>
    /// How much wider a planet's glow grows than its core, at full brilliance. Larger than the star
    /// glow: a planet outshining every star around it is the thing that makes a player look twice.
    /// </summary>
    private const float PlanetGlowSizeRange = 1.8f;
    private const float PlanetGlowMaxAlpha = 0.5f;

    /// <summary>
    /// A comet sits just inside the star sphere, on the meteors' side. Its tail is drawn as geometry
    /// rather than as a sprite, and a ribbon coplanar with the billboards it starts from would fight
    /// them for depth along its whole length.
    /// </summary>
    private const float CometSkyDistance = 39.9f;

    /// <summary>
    /// A comet is a fuzzy object, not a point. The glow runs much wider than a planet's and carries
    /// most of the coma, which is what stops a comet reading as a slightly odd star with a streak
    /// attached.
    /// </summary>
    private const float CometGlowSizeRange = 3.4f;
    private const float CometGlowMaxAlpha = 0.55f;
    /// <summary>
    /// Naked-eye width of a constellation line, scaled by the scope's field so it holds that width on
    /// screen at any magnification.
    /// </summary>
    private const float ConstellationLineWidthDeg = 0.10f;

    /// <summary>
    /// How far short of each star its lines stop. Without it a pattern reads as lines with stars
    /// buried under their ends, rather than as stars joined by lines.
    /// </summary>
    private const float ConstellationLineEndGapDeg = 0.35f;
    private const double FaintStarMagnitudeThreshold = 2.5;

    /// <summary>How often the cost and draw summaries are written to the debug log while the sky is drawing.</summary>
    public const double SkyDrawLogIntervalSeconds = 30.0;

    private static ICoreClientAPI? api;
    private static AstraTerraConfig? config;
    private static StarCatalog? catalog;

    // The shipped Milky Way is this galaxy seen from Earth. Once another mod replaces the star
    // catalog the sky is somewhere else, and that mod draws its own galaxy, so the band is hidden.
    private static bool shippedMilkyWayHidden;
    private static IReadOnlyList<MeteorShowerEntry> meteorShowers = Array.Empty<MeteorShowerEntry>();
    private static PlanetCatalog? planetCatalog;
    private static CometCatalog? cometCatalog;
    private static PlanetRenderModel? planetModel;
    private static PlanetDiscRenderModel? planetDiscModel;
    private static int planetDiscModelDaysPerYear;
    private static CometRenderModel? cometModel;
    private static int cometModelDaysPerYear;
    private static int planetModelDaysPerYear;
    private static double planetModelHoursPerDay;
    private static MeteorShowerVisualModel meteorVisuals = new();
    private static readonly SkyPassMetrics Metrics = new();
    private static readonly RenderedStar[] NoStars = [];
    private static readonly RenderedPlanet[] NoPlanets = [];
    private static readonly RenderedComet[] NoComets = [];
    private static double secondsSinceLastSkipLog;
    private static bool starTextureLoadFailed;
    private static bool faintStarTextureLoadFailed;
    private static bool telescopeStarTextureLoadFailed;
    private static bool telescopeFaintStarTextureLoadFailed;
    private static bool telescopePlanetTextureLoadFailed;
    private static bool skyMarkTextureLoadFailed;
    private static bool milkyWayTextureLoadFailed;
    private static bool forceDaylightStars;
    private static bool renderingDisabledAfterFailure;
    private static int starTextureId;
    private static int faintStarTextureId;
    private static int telescopeStarTextureId;
    private static int telescopeFaintStarTextureId;
    private static int telescopePlanetTextureId;
    private static int skyMarkTextureId;
    // Loaded by SkyTextureLoader rather than the game's cache, so this pass owns it; see Reset.
    private static LoadedTexture? milkyWayTexture;
    private static MeshRef? milkyWayMesh;

    // One buffer per plate, keyed by the catalog id that outlives any single projection. See
    // EnsureDeepSkyPlateMeshes for why they are not batched into one.
    private static readonly Dictionary<string, MeshRef> DeepSkyPlateMeshes = new(StringComparer.Ordinal);
    // What the scope resolves: a planet's disc and the moons beside it. One mesh apiece, for the
    // same reason a plate has one -- each carries its own picture, so there is nothing to batch.
    private static readonly Dictionary<string, MeshRef> PlanetDiscMeshes = new(StringComparer.Ordinal);
    private static readonly List<RenderedPlanetDisc> ProjectedPlanetDiscs = new(16);
    private static readonly List<string> RetainedDiscIds = new(16);
    private static readonly List<string> StaleDiscIds = new(16);
    private static readonly HashSet<string> DiscsReportedWithoutTexture = new(StringComparer.Ordinal);
    private static bool planetDiscMeshesDirty = true;

    // How wide each planet is being drawn, for the star pass: a planet that has become a disc no
    // longer wants the sprite that stood in for one.
    private static readonly Dictionary<string, double> DiscWidthByPlanetId = new(StringComparer.Ordinal);
    private static double cachedPlanetDiscLatitudeDeg = double.NaN;
    private static double cachedPlanetDiscSiderealDeg = double.NaN;
    private static int cachedStarMeshDiscSignature;
    private static readonly HashSet<string> RetainedPlateIds = new(StringComparer.Ordinal);
    private static readonly List<string> StalePlateIds = new(16);
    private static bool deepSkyPlateMeshesDirty = true;
    private static MeshRef? meteorStreakMesh;
    private static MeshRef? cometTailMesh;
    private static MeshRef? constellationLineMesh;

    // One mesh per sprite in play, rebuilt only when the projection is. There is no texture atlas
    // here and none is needed: the sky only ever draws two star sprites at a time (bright and faint,
    // or their scoped equivalents) plus one for the planets, so grouping by sprite collapses about
    // 3000 draw calls into three without touching the art.
    private static readonly List<SkyBillboard> BrightStarBillboards = new(6000);
    private static readonly List<SkyBillboard> FaintStarBillboards = new(6000);
    private static readonly List<SkyBillboard> PlanetBillboards = new(32);
    private static readonly List<SkyBillboard> CometBillboards = new(16);
    private static MeshRef? brightStarMesh;
    private static MeshRef? faintStarMesh;
    private static MeshRef? planetMesh;
    private static MeshRef? cometMesh;
    private static int brightStarMeshCapacity;
    private static int faintStarMeshCapacity;
    private static int planetMeshCapacity;
    private static int cometMeshCapacity;

    // CPU-side copies of the four batches, refilled in place on each rebuild. The upload copies the
    // vertices out, so the next rebuild can reuse the same arrays.
    private static MeshData? brightStarMeshData;
    private static MeshData? faintStarMeshData;
    private static MeshData? planetMeshData;
    private static MeshData? cometMeshData;
    private static float cachedStarMeshAngularScale = float.NaN;
    private static bool cachedStarMeshScoped;
    private static int cachedStarMeshPlateSignature;
    private static readonly List<DeepSkyPlateField> PlateFields = new(64);

    // The globes drawn over this star field, and the same reduced to what the star loop asks of
    // them. Refilled per frame, and the fields rebuilt only when the batch is.
    private static readonly List<SkyOccultingDisc> OccultingDiscs = new(8);
    private static readonly List<SkyOccultingField> OccultingFields = new(8);
    private static int cachedStarMeshOcculterSignature;

    // The plates are projected on the same threshold as the stars rather than every frame: a
    // photograph spanning degrees of sky does not move meaningfully in a twentieth of one, and
    // reprojecting fifty of them per frame was allocating a list of records and their corners each
    // time.
    private static readonly List<RenderedDeepSkyObject> ProjectedDeepSkyObjects = new(64);
    private static double cachedDeepSkyLatitudeDeg = double.NaN;
    private static double cachedDeepSkySiderealDeg = double.NaN;
    private static double cachedDeepSkyBrightnessBias = double.NaN;
    private static bool starMeshesDirty = true;
    private static int constellationLineMeshCapacity;
    private static int constellationLineMeshDrawnCount;
    private static float constellationLineMeshWidthDeg = float.NaN;
    private static IReadOnlyList<SkyConstellationLine>? constellationLineMeshLines;

    // The sky pass runs on the render thread every frame it draws, over a catalog of five thousand
    // stars. Everything below exists so that pass allocates nothing and repeats no work: buffers are
    // reused between frames, and the projection is only redone when the sky has actually turned far
    // enough to see. Rebuilding it per frame cost over 10 ms and a gigabyte of garbage a minute,
    // which players saw as stutter, lag spikes and a client that would not give memory back.
    private static readonly List<RenderedStar> ProjectedStars = new(6000);
    private static readonly List<RenderedStar> DrawableStars = new(6000);
    private static readonly List<RenderedPlanet> DrawablePlanets = new(16);

    // Vec4f is a class in the Vintage Story API, so a tint built per body per frame is thousands of
    // heap objects a second. The shader uploads a uniform the moment it is assigned, so one mutable
    // instance can serve every draw.
    private static readonly Vec4f ScratchTint = new(1f, 1f, 1f, 1f);

    // What the weather's fog lets through of everything behind it this frame. Scene fog is switched
    // off for this pass, so without this a dust storm -- nearly all fog and hardly any cloud -- left
    // a clear starry sky over a dark night. Clouds are not counted: they are drawn after the sky and
    // cover it themselves.
    private static float fogOpacity = 1f;

    // The air above the player this frame. The game's cloud layer, drawn after the sky, lets a
    // bright body shine through its thin parts, so planets take the cloud veil as well as the fog;
    // the faint stars do not need it.
    private static SkyAir skyAir = SkyAir.ClearNight;
    private static readonly Vec4f ScratchLight = new(1f, 1f, 1f, 1f);

    // The fog the sky is drawn under, which is none. Black rather than white so that the one term
    // this pass cannot switch off -- flat fog, set globally from the world's own fog banks -- puts
    // the sky out rather than painting it a solid sheet of colour.
    private static readonly Vec4f NoFog = new(0f, 0f, 0f, 1f);
    private static readonly Dictionary<int, RenderedStar> VisibleStarsByHip = new(6000);
    private static double cachedStarLatitudeDeg = double.NaN;
    private static double cachedStarSiderealDeg = double.NaN;
    private static double cachedStarBrightnessBias = double.NaN;
    private static string? cachedJournalJson;
    private static ConstellationJournal? cachedJournal;
    private static ConstellationJournal? cachedDotsJournal;
    private static string? cachedDiscFigureJson;
    private static SkyDiscFigure? cachedDiscFigure;
    private static SkyDiscFigure? cachedDotsDiscFigure;
    private static IReadOnlyList<SkyConstellationLine>? cachedConstellationLines;

    /// <summary>The figures the sky is drawing this frame: the book's, the disc's, or both.</summary>
    private static readonly List<ConstellationRecord> ConstellationRecords = new(64);

    /// <summary>
    /// How far the sky must turn, or the observer move, before the star projection is redone.
    /// </summary>
    /// <remarks>
    /// At Vintage Story's default time speed the sky turns about a quarter of a degree a second, so
    /// this refreshes a handful of times a second instead of sixty.
    /// <para>
    /// This no longer decides how smoothly the sky moves, only how often brightness and horizon
    /// culling are re-evaluated. The turn itself is carried every frame by
    /// <see cref="SkyResidualRotation"/>. It used to decide both, on the reasoning that a twentieth
    /// of a degree sits well inside a half-degree sprite -- true at the naked eye, where it is under
    /// a pixel, and wrong through a telescope, where the same angle is seven pixels at the brass
    /// scope's full zoom and fourteen at the precision scope's, arriving several times a second as a
    /// visible step.
    /// </para>
    /// </remarks>
    private const double StarRefreshThresholdDeg = 0.05;

    // The band's own threshold is five times the stars'. Its mesh carries no detail of its own —
    // every feature in it is a texel, carried along by the same rotation the star batches use — so
    // rebuilding it only re-evaluates the horizon fade, which moves a degree in four minutes.
    private const double MilkyWayRefreshThresholdDeg = 0.25;
    private static double cachedMilkyWayLatitudeDeg = double.NaN;
    private static double cachedMilkyWaySiderealDeg = double.NaN;
    private static readonly Dictionary<string, LoadedTexture> DeepSkyTextures = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> FailedDeepSkyTexturePaths = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> PlatesReportedWithoutTexture = new(StringComparer.Ordinal);

    public static bool ForceDaylightStars => forceDaylightStars;

    /// <summary>
    /// What the sky is currently drawing from, which is worth being able to read back when two mods
    /// hand catalogs to each other and the question is which one won.
    /// </summary>
    public static int CatalogStarCount => catalog?.Stars.Count ?? 0;
    public static int CatalogPlanetCount => planetCatalog?.Planets.Count ?? 0;
    public static int CatalogCometCount => cometCatalog?.Comets.Count ?? 0;
    public static int CatalogMeteorShowerCount => meteorShowers.Count;

    public static bool ShouldRenderVanillaStarfield
        => config is null || StarfieldModeParser.ShowsVanilla(config.GetStarfieldMode());

    public static void Initialize(
        ICoreClientAPI clientApi,
        AstraTerraConfig loadedConfig,
        StarCatalog loadedCatalog,
        IReadOnlyList<MeteorShowerEntry> loadedMeteorShowers,
        PlanetCatalog? loadedPlanets = null,
        CometCatalog? loadedComets = null)
    {
        ArgumentNullException.ThrowIfNull(loadedMeteorShowers);
        Reset();
        api = clientApi;
        config = loadedConfig;
        catalog = loadedCatalog;
        meteorShowers = loadedMeteorShowers;
        planetCatalog = loadedPlanets;
        cometCatalog = loadedComets;
        meteorVisuals = new MeteorShowerVisualModel((ulong)Environment.TickCount64);
        clientApi.Logger.Notification(
            "AstraTerra sky renderer initialized: renderPass=sunMoon3D; minSize={0:0.0}px; maxSize={1:0.0}px; angularScale={2:0.000}deg/px; meteorShowers={3}; planets={4}; comets={5}",
            StarBillboardSizing.MinimumCoreDiameterPixels,
            StarBillboardSizing.MaximumCoreDiameterPixels,
            StarAngularSizePerPixelDeg,
            meteorShowers.Count,
            planetCatalog?.Planets.Count ?? 0,
            cometCatalog?.Comets.Count ?? 0);
    }

    /// <summary>
    /// Swaps in a different set of stars while the sky is already drawing, for mods that author the
    /// starfield from the world seed rather than shipping it as an asset. Those catalogs only exist
    /// once the server has told the client which sky this save has, which is long after
    /// <see cref="Initialize"/> runs.
    /// </summary>
    /// <remarks>
    /// The projected buffers are keyed on latitude, sidereal angle and brightness bias, none of
    /// which change when the catalog does, so they have to be dropped explicitly or the old sky
    /// keeps drawing until the player walks far enough to move the cache.
    /// </remarks>
    public static void ReplaceCatalog(StarCatalog replacement)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        catalog = replacement;
        ClearProjectedStars();

        // The plates come from the same catalog, and are held to a projection that would otherwise
        // keep drawing the sky this replaced.
        ProjectedDeepSkyObjects.Clear();
        PlatesReportedWithoutTexture.Clear();
        cachedDeepSkySiderealDeg = double.NaN;
        deepSkyPlateMeshesDirty = true;
        shippedMilkyWayHidden = true;
        api?.Logger.Notification(
            "AstraTerra sky renderer catalog replaced: stars={0}; deepSkyObjects={1}; shippedMilkyWay=hidden",
            replacement.Stars.Count,
            replacement.DeepSkyObjects.Count);
    }

    /// <summary>
    /// Whether the shipped Milky Way is hidden because another mod replaced the star catalog.
    /// </summary>
    public static bool ShippedMilkyWayHidden => shippedMilkyWayHidden;

    /// <summary>
    /// Replaces the planets, or passes null for a sky that has none. See
    /// <see cref="ReplaceCatalog"/> for why this happens after startup.
    /// </summary>
    /// <remarks>
    /// The render model is derived from the catalog and the world's calendar, so it is dropped along
    /// with its calendar cache keys; the next frame rebuilds it against whatever is here now.
    /// </remarks>
    public static void ReplacePlanetCatalog(PlanetCatalog? replacement)
    {
        planetCatalog = replacement;
        planetModel = null;
        planetModelDaysPerYear = 0;
        planetModelHoursPerDay = 0;
        planetDiscModel = null;
        planetDiscModelDaysPerYear = 0;
        ProjectedPlanetDiscs.Clear();
        DiscWidthByPlanetId.Clear();
        DiscsReportedWithoutTexture.Clear();
        cachedPlanetDiscLatitudeDeg = double.NaN;
        cachedPlanetDiscSiderealDeg = double.NaN;
        planetDiscMeshesDirty = true;
        starMeshesDirty = true;
        api?.Logger.Notification(
            "AstraTerra sky renderer planets replaced: planets={0}",
            replacement?.Planets.Count ?? 0);
    }

    /// <summary>Replaces the comets, or passes null for a sky that has none.</summary>
    public static void ReplaceCometCatalog(CometCatalog? replacement)
    {
        cometCatalog = replacement;
        cometModel = null;
        cometModelDaysPerYear = 0;
        api?.Logger.Notification(
            "AstraTerra sky renderer comets replaced: comets={0}",
            replacement?.Comets.Count ?? 0);
    }

    /// <summary>
    /// Replaces the meteor showers; an empty list is a sky with none.
    /// </summary>
    /// <remarks>
    /// Showers in flight are cleared too. They were spawned from the old streams, and a radiant that
    /// no longer exists has nowhere to fall from.
    /// </remarks>
    public static void ReplaceMeteorShowers(IReadOnlyList<MeteorShowerEntry> replacement)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        meteorShowers = replacement;
        meteorVisuals.Clear();
        api?.Logger.Notification(
            "AstraTerra sky renderer meteor showers replaced: showers={0}",
            replacement.Count);
    }

    /// <summary>
    /// Builds the planet model on demand rather than at startup, because a client only learns the
    /// world's <c>daysPerYear</c> when the server hands it over, and that number sets how fast every
    /// orbit runs.
    /// </summary>
    private static PlanetRenderModel? ResolvePlanetModel(int daysPerYear, double hoursPerDay)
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

    /// <summary>
    /// The model behind the resolved discs, built on demand like the planet model it shares a
    /// catalog with.
    /// </summary>
    private static PlanetDiscRenderModel? ResolvePlanetDiscModel(int daysPerYear)
    {
        if (planetCatalog is null)
        {
            return null;
        }

        if (planetDiscModel is null || daysPerYear != planetDiscModelDaysPerYear)
        {
            planetDiscModel = new PlanetDiscRenderModel(planetCatalog, daysPerYear);
            planetDiscModelDaysPerYear = daysPerYear;
        }

        return planetDiscModel;
    }

    /// <summary>
    /// Built on demand for the same reason the planet model is: a client only learns the world's
    /// <c>daysPerYear</c> from the server, and that is the clock every apparition is authored
    /// against.
    /// </summary>
    private static CometRenderModel? ResolveCometModel(int daysPerYear)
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

    public static void Reset()
    {
        shippedMilkyWayHidden = false;
        milkyWayMesh?.Dispose();
        milkyWayMesh = null;
        foreach (var plateMesh in DeepSkyPlateMeshes.Values)
        {
            plateMesh.Dispose();
        }

        foreach (var discMesh in PlanetDiscMeshes.Values)
        {
            discMesh.Dispose();
        }

        PlanetDiscMeshes.Clear();
        ProjectedPlanetDiscs.Clear();
        DiscWidthByPlanetId.Clear();
        DiscsReportedWithoutTexture.Clear();
        RetainedDiscIds.Clear();
        StaleDiscIds.Clear();
        cachedPlanetDiscLatitudeDeg = double.NaN;
        cachedPlanetDiscSiderealDeg = double.NaN;
        planetDiscMeshesDirty = true;
        DeepSkyPlateMeshes.Clear();
        PlatesReportedWithoutTexture.Clear();
        RetainedPlateIds.Clear();
        StalePlateIds.Clear();
        deepSkyPlateMeshesDirty = true;
        ProjectedDeepSkyObjects.Clear();
        cachedDeepSkyLatitudeDeg = double.NaN;
        cachedDeepSkySiderealDeg = double.NaN;
        cachedDeepSkyBrightnessBias = double.NaN;
        meteorStreakMesh?.Dispose();
        meteorStreakMesh = null;
        cometTailMesh?.Dispose();
        cometTailMesh = null;
        constellationLineMesh?.Dispose();
        constellationLineMesh = null;
        brightStarMesh?.Dispose();
        brightStarMesh = null;
        faintStarMesh?.Dispose();
        faintStarMesh = null;
        planetMesh?.Dispose();
        planetMesh = null;
        cometMesh?.Dispose();
        cometMesh = null;
        brightStarMeshCapacity = 0;
        faintStarMeshCapacity = 0;
        planetMeshCapacity = 0;
        cometMeshCapacity = 0;
        brightStarMeshData = null;
        faintStarMeshData = null;
        planetMeshData = null;
        cometMeshData = null;
        cachedStarMeshAngularScale = float.NaN;
        cachedStarMeshPlateSignature = 0;
        cachedStarMeshOcculterSignature = 0;
        PlateFields.Clear();
        OccultingDiscs.Clear();
        OccultingFields.Clear();
        starMeshesDirty = true;
        BrightStarBillboards.Clear();
        FaintStarBillboards.Clear();
        PlanetBillboards.Clear();
        CometBillboards.Clear();
        constellationLineMeshCapacity = 0;
        constellationLineMeshDrawnCount = 0;
        constellationLineMeshWidthDeg = float.NaN;
        constellationLineMeshLines = null;
        api = null;
        config = null;
        catalog = null;
        meteorShowers = Array.Empty<MeteorShowerEntry>();
        planetCatalog = null;
        planetModel = null;
        planetDiscModel = null;
        cometCatalog = null;
        cometModel = null;
        cometModelDaysPerYear = 0;
        planetModelDaysPerYear = 0;
        planetModelHoursPerDay = 0;
        planetDiscModelDaysPerYear = 0;
        meteorVisuals.Clear();
        Metrics.Reset();
        SkyRenderPaths.Reset();
        ProjectedStars.Clear();
        DrawableStars.Clear();
        DrawablePlanets.Clear();
        VisibleStarsByHip.Clear();
        cachedStarLatitudeDeg = double.NaN;
        cachedStarSiderealDeg = double.NaN;
        cachedStarBrightnessBias = double.NaN;
        cachedJournalJson = null;
        cachedJournal = null;
        cachedDotsJournal = null;
        cachedDiscFigureJson = null;
        cachedDiscFigure = null;
        cachedDotsDiscFigure = null;
        ConstellationRecords.Clear();
        cachedConstellationLines = null;
        secondsSinceLastSkipLog = 0;
        starTextureLoadFailed = false;
        faintStarTextureLoadFailed = false;
        telescopeStarTextureLoadFailed = false;
        telescopeFaintStarTextureLoadFailed = false;
        telescopePlanetTextureLoadFailed = false;
        skyMarkTextureLoadFailed = false;
        milkyWayTextureLoadFailed = false;
        forceDaylightStars = false;
        renderingDisabledAfterFailure = false;
        starTextureId = 0;
        faintStarTextureId = 0;
        telescopeStarTextureId = 0;
        telescopeFaintStarTextureId = 0;
        telescopePlanetTextureId = 0;
        skyMarkTextureId = 0;
        milkyWayTexture?.Dispose();
        milkyWayTexture = null;
        cachedMilkyWayLatitudeDeg = double.NaN;
        cachedMilkyWaySiderealDeg = double.NaN;
        foreach (var plateTexture in DeepSkyTextures.Values)
        {
            plateTexture.Dispose();
        }

        DeepSkyTextures.Clear();
        FailedDeepSkyTexturePaths.Clear();
    }

    public static string SetForceDaylightStars(bool enabled)
    {
        forceDaylightStars = enabled;
        api?.Logger.Notification("AstraTerra daylight star override: enabled={0}", forceDaylightStars);
        return forceDaylightStars
            ? "AstraTerra daylight star override enabled. Stars and constellation lines will render during daylight."
            : "AstraTerra daylight star override disabled. Stars now follow normal daylight visibility.";
    }

    public static bool ShouldRenderForDarkness(double naturalDarkness, bool forceDaylight)
    {
        return forceDaylight || naturalDarkness > MinimumSkyRenderDarkness;
    }

    public static void Postfix(SystemRenderSunMoon __instance, float dt)
    {
        if (renderingDisabledAfterFailure)
        {
            return;
        }

        try
        {
            var start = Stopwatch.GetTimestamp();
            Metrics.BeginFrame();
            var drew = PostfixCore(__instance, dt);
            var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (drew)
            {
                Metrics.EndFrame(elapsed);
            }

            // Reported whether it drew or not, unlike the pass's own metrics: the frame budget wants
            // what this pass costs a frame, and a daylight frame it returned straight out of is a
            // frame it cost nearly nothing. Averaging only over the nights would hide that.
            RenderCostLog.Record("AstraTerraSkyPass", elapsed);
        }
        catch (Exception exception)
        {
            renderingDisabledAfterFailure = true;
            try
            {
                api?.Logger.Warning("AstraTerra disabled sky rendering after an unexpected error: {0}", exception);
            }
            catch
            {
                // Avoid surfacing cleanup/logging failures back into Vintage Story's render loop.
            }
        }
    }

    /// <summary>Draws the sky, and reports whether it drew anything worth timing.</summary>
    private static bool PostfixCore(SystemRenderSunMoon __instance, float dt)
    {
        if (api is null || config is null || catalog is null)
        {
            return false;
        }

        if (!StarfieldModeParser.ShowsAstraTerra(config.GetStarfieldMode()))
        {
            meteorVisuals.Clear();
            return false;
        }

        var calendar = api.World.Calendar;
        var skyDaylight = SkyDaylight.Read(api);
        var naturalDarkness = 1.0 - skyDaylight;
        var renderDarkness = forceDaylightStars ? 1.0 : naturalDarkness;
        if (!ShouldRenderForDarkness(naturalDarkness, forceDaylightStars))
        {
            meteorVisuals.Clear();
            LogSkyStep(dt, "skipped daylight: daylight={0:0.00}; darkness={1:0.00}", skyDaylight, naturalDarkness);
            return false;
        }

        // No sky-exposure gate here, and none belongs here. This pass draws inside the sun/moon
        // render (Opaque 0.3), before opaque terrain (0.37), so terrain painted afterwards occludes
        // the stars per pixel -- which is precisely how vanilla's own starfield works:
        // SystemRenderNightSky draws at Opaque 0.1 with the depth test off and no exposure check of
        // any kind, and is still not visible from inside a cave.
        //
        // A whole-sky gate cannot express "sky visible in that direction", so it can only ever be
        // wrong in one direction or the other: a rain-map check hid the sky under any tree, and a
        // light-level check hid it from a player standing indoors looking out of a window. The
        // renderers that genuinely cannot be occluded -- the grid, the overlay, the sextant readout,
        // all of which draw after terrain -- ask SkyExposure instead.
        var playerPos = api.World.Player.Entity.Pos;

        var latitude = LatitudeMapper.MapGameLatitude(playerPos.Z, calendar.OnGetLatitude is null ? null : z => calendar.OnGetLatitude(z));
        var longitude = ObserverLongitude.ForObserver(playerPos.X, api.World);
        var localSiderealAngle = CelestialMath.GetVanillaAlignedLocalSiderealAngle(
            calendar.TotalDays,
            Math.Max(1, calendar.DaysPerYear),
            Math.Max(1.0, calendar.HoursPerDay),
            longitude);
        var brightnessBias = config.StarBrightnessBias * (float)renderDarkness;
        // The band answers to the night rather than to the star brightness bias: it is surface
        // brightness, and it goes first when the sky is anything but properly dark.
        var milkyWayAlpha = !shippedMilkyWayHidden && SkyRenderPaths.IsEnabled(SkyRenderPath.MilkyWay)
            ? MilkyWayVisibility.CalculateOpacity(
                renderDarkness,
                calendar.MoonPhaseBrightness,
                config.GetMilkyWayBrightness()) *
                MilkyWayVisibility.CalculateZoomFade(TelescopeScopeState.IsScoped ? TelescopeScopeState.GetFovMultiplier() : 1f)
            : 0f;
        // The projection feeds both the stars and the constellation lines, so it is skipped only when
        // neither will be drawn. That is what makes `.stars render stars off` plus
        // `.stars render constellations off` measure the projection's cost and not just its draw.
        var starsNeeded = SkyRenderPaths.IsEnabled(SkyRenderPath.Stars) || SkyRenderPaths.IsEnabled(SkyRenderPath.Constellations);
        var starsRefreshed = starsNeeded
            ? EnsureProjectedStars(catalog.Stars, latitude, localSiderealAngle, brightnessBias)
            : ClearProjectedStars();
        var visibleStars = ProjectedStars;
        var drawableStars = DrawableStars;
        var solarLongitude = CelestialMath.GetSolarLongitudeDegrees(
            calendar.TotalDays,
            Math.Max(1, calendar.DaysPerYear));
        var meteorReadings = MeteorShowerActivity.ReadAll(
            meteorShowers,
            solarLongitude,
            latitude,
            localSiderealAngle,
            naturalDarkness,
            calendar.MoonPhaseBrightness);
        var meteorStreaks = meteorVisuals.Advance(
            dt,
            meteorReadings,
            config.GetDebugMeteorRateMultiplier());
        var visiblePlanets = ResolvePlanetModel(Math.Max(1, calendar.DaysPerYear), Math.Max(1.0, calendar.HoursPerDay))
            ?.ProjectVisiblePlanets(calendar.TotalDays, latitude, localSiderealAngle, brightnessBias)
            ?? (IReadOnlyList<RenderedPlanet>)Array.Empty<RenderedPlanet>();
        var drawablePlanets = FilterDrawablePlanets(visiblePlanets);

        // The sun's own direction is what aims every tail, so it is read here once and handed down
        // rather than resolved per comet. Below the horizon is the normal case and works the same:
        // what matters is the angle from the comet to the sun, not whether the sun has risen.
        var sunPosition = calendar.GetSunPosition(playerPos.XYZ, calendar.TotalDays);
        var visibleComets = ResolveCometModel(Math.Max(1, calendar.DaysPerYear))
            ?.ProjectVisibleComets(
                calendar.TotalDays,
                latitude,
                localSiderealAngle,
                brightnessBias,
                new SkyDirection(sunPosition.X, sunPosition.Y, sunPosition.Z))
            ?? (IReadOnlyList<RenderedComet>)NoComets;
        // Only a telescope resolves a planet into a disc, so nothing is placed for the naked eye.
        EnsureProjectedPlanetDiscs(
            TelescopeScopeState.IsScoped,
            calendar.TotalDays,
            Math.Max(1, calendar.DaysPerYear),
            latitude,
            localSiderealAngle,
            brightnessBias,
            new SkyDirection(sunPosition.X, sunPosition.Y, sunPosition.Z));

        // The scope's deep-sky plates are the one thing that can still be worth drawing with no star
        // above the horizon, so they keep the pass alive.
        if (drawableStars.Count == 0 && drawablePlanets.Count == 0 && visibleComets.Count == 0 && meteorStreaks.Count == 0 && milkyWayAlpha <= 0f && !TelescopeScopeState.IsScoped)
        {
            LogSkyStep(
                dt,
                "skipped no drawable sky objects: catalog={0}; visibleStars={1}; meteorShowers={2}; latitude={3:0.0}; localSidereal={4:0.0}; brightnessBias={5:0.00}",
                catalog.Stars.Count,
                visibleStars.Count,
                meteorShowers.Count,
                latitude,
                localSiderealAngle,
                brightnessBias);
            return false;
        }

        // Reading the book means deserializing its journal, which is far too much work to repeat
        // sixty times a second for a page that has not changed. The written JSON is the key.
        var journal = ReadJournalCached(ConstellationBookService.FindHeldBook(api.World.Player));

        // The disc carries its own figure and shows it from either hand, so it is a second source of
        // lines and cached the same way — by the text on the object, which is what actually changes.
        var discFigure = ReadDiscFigureCached(SkyDiscHeld.Find(api.World.Player));
        var scoped = TelescopeScopeState.IsScoped;
        var fovMultiplier = scoped ? TelescopeScopeState.GetFovMultiplier() : 1.0f;
        var starAngularScale = StarBillboardSizing.CalculateStarAngularScale(scoped, fovMultiplier)
            * SextantReadingState.FieldMultiplier;
        IReadOnlyList<SkyConstellationLine> constellationLines = Array.Empty<SkyConstellationLine>();
        if (journal is not null || discFigure is not null)
        {
            // A ribbon spans a whole edge, so unlike the dotted trail it replaced, nothing about its
            // layout depends on the magnification: only the mesh's width does.
            if (starsRefreshed
                || cachedConstellationLines is null
                || !ReferenceEquals(journal, cachedDotsJournal)
                || !ReferenceEquals(discFigure, cachedDotsDiscFigure))
            {
                VisibleStarsByHip.Clear();
                foreach (var star in drawableStars)
                {
                    VisibleStarsByHip[star.Hip] = star;
                }

                ConstellationRecords.Clear();
                if (journal is not null)
                {
                    ConstellationRecords.AddRange(journal.Constellations);
                }

                if (discFigure is not null)
                {
                    ConstellationRecords.Add(discFigure.AsRecord());
                }

                var constellationSegments = ConstellationRenderModel.BuildConstellationSegments(ConstellationRecords, VisibleStarsByHip);
                cachedConstellationLines = ConstellationRenderModel.BuildSkyLines(constellationSegments);
                cachedDotsJournal = journal;
                cachedDotsDiscFigure = discFigure;
            }

            constellationLines = cachedConstellationLines;
        }

        EnsureStarTextures(api);
        if (starTextureId == 0 || faintStarTextureId == 0 || telescopeStarTextureId == 0 || telescopeFaintStarTextureId == 0)
        {
            LogSkyStep(
                dt,
                "skipped missing star texture: main={0}/{1}; faint={2}/{3}; telescopeMain={4}/{5}; telescopeFaint={6}/{7}",
                starTextureId,
                starTextureLoadFailed,
                faintStarTextureId,
                faintStarTextureLoadFailed,
                telescopeStarTextureId,
                telescopeStarTextureLoadFailed,
                telescopeFaintStarTextureId,
                telescopeFaintStarTextureLoadFailed);
            return false;
        }

        EnsureSkyMarkTexture(api);

        EnsureProjectedDeepSkyObjects(
            TelescopeScopeState.IsScoped ? catalog.DeepSkyObjects : Array.Empty<DeepSkyObjectEntry>(),
            latitude,
            localSiderealAngle,
            brightnessBias);
        var visibleDeepSkyObjects = ProjectedDeepSkyObjects;

        var quadModel = QuadModelRefField?.GetValue(__instance) as MeshRef;
        var imageSize = ImageSizeField?.GetValue(__instance) as int? ?? 256;
        if (quadModel is null)
        {
            LogSkyStep(dt, "skipped missing sun/moon quad mesh: quadField={0}; imageSize={1}", QuadModelRefField?.Name ?? "<missing>", imageSize);
            return false;
        }

        // Everything projected above is current. The star and planet buffers are not: they are held
        // to the sidereal angle they were last built at, and the sky has kept turning since. One
        // rotation puts them back where they belong, per frame and per batch rather than per star.
        var starResidualRotation = SkyResidualRotation.Build(
            cachedStarLatitudeDeg,
            CelestialMath.ShortestAngularDistanceDegrees(cachedStarSiderealDeg, localSiderealAngle));

        // The plates are held to their own projection, which refreshes on the same threshold but not
        // necessarily on the same frame -- the star path can be switched off entirely while the
        // scope still has photographs to draw -- so they carry their own turn.
        var deepSkyResidualRotation = SkyResidualRotation.Build(
            cachedDeepSkyLatitudeDeg,
            CelestialMath.ShortestAngularDistanceDegrees(cachedDeepSkySiderealDeg, localSiderealAngle));

        // The discs are held to their own projection for the same reason, and refreshed on the same
        // threshold, so they carry their own turn too.
        var planetDiscResidualRotation = SkyResidualRotation.Build(
            cachedPlanetDiscLatitudeDeg,
            CelestialMath.ShortestAngularDistanceDegrees(cachedPlanetDiscSiderealDeg, localSiderealAngle));

        var milkyWay = PrepareMilkyWay(api, milkyWayAlpha, latitude, localSiderealAngle);

        // Everything drawn as a globe in front of this star field, so the batch can leave out the
        // stars behind it. Gathered here rather than left to the passes that draw those globes,
        // because every one of them draws after this one.
        GatherOccultingDiscs(calendar, playerPos.XYZ, longitude);

        RenderSky(
            api,
            drawableStars,
            drawablePlanets,
            visibleComets,
            visibleDeepSkyObjects,
            ProjectedPlanetDiscs,
            constellationLines,
            meteorStreaks,
            FindStrongestReading(meteorReadings),
            milkyWay,
            starResidualRotation,
            deepSkyResidualRotation,
            planetDiscResidualRotation,
            starAngularScale,
            quadModel,
            imageSize,
            dt,
            (float)skyDaylight,
            playerPos.Yaw,
            playerPos.Pitch,
            forceDaylightStars);

        return true;
    }

    private static void RenderSky(
        ICoreClientAPI clientApi,
        IReadOnlyList<RenderedStar> visibleStars,
        IReadOnlyList<RenderedPlanet> visiblePlanets,
        IReadOnlyList<RenderedComet> visibleComets,
        IReadOnlyList<RenderedDeepSkyObject> visibleDeepSkyObjects,
        IReadOnlyList<RenderedPlanetDisc> planetDiscs,
        IReadOnlyList<SkyConstellationLine> constellationLines,
        IReadOnlyList<RenderedMeteorStreak> meteorStreaks,
        MeteorShowerReading? strongestMeteorReading,
        MilkyWayDraw milkyWay,
        Matrix4 starResidualRotation,
        Matrix4 deepSkyResidualRotation,
        Matrix4 planetDiscResidualRotation,
        float starAngularScale,
        MeshRef quadModel,
        int imageSize,
        float deltaTime,
        float daylight,
        double yaw,
        double pitch,
        bool forceDaylight)
    {
        var render = clientApi.Render;
        var shader = render.StandardShader;
        var useTelescopeSprites = TelescopeScopeState.IsScoped;
        var brightStarTextureId = useTelescopeSprites ? telescopeStarTextureId : starTextureId;
        var dimStarTextureId = useTelescopeSprites ? telescopeFaintStarTextureId : faintStarTextureId;

        // Naked-eye planets share the star sprite: at roughly eight screen pixels no sprite's shape
        // survives, and tint plus glow carry the difference. Under the scope the billboard is
        // magnified up to sixteen times, the shape becomes the whole picture, and a planet gets its
        // own resolved disc. Falls back to the star sprite rather than dropping the planet.
        var planetTextureId = useTelescopeSprites && telescopePlanetTextureId != 0
            ? telescopePlanetTextureId
            : brightStarTextureId;

        // Billboards are sized in degrees, so magnification would otherwise enlarge them. A star has
        // to shrink back to a point under the scope, both because that is what an eyepiece shows and
        // because the deep-sky plates it is drawn over carry their own stars at 0.002 to 0.03 deg.
        // The star scale arrives from the caller, which also widens the constellation lines by it,
        // so a line keeps its thickness against the stars it joins at any magnification.
        var fovMultiplier = useTelescopeSprites ? TelescopeScopeState.GetFovMultiplier() : 1.0f;
        var naturalDarkness = 1.0 - daylight;
        // The sextant's low-power scope keeps the naked-eye sprites, so it only needs their size held.
        var sextantField = SextantReadingState.FieldMultiplier;
        var brightStarAngularScale = sextantField * StarBillboardSizing.CalculateBrightStarAngularScale(useTelescopeSprites, fovMultiplier);
        var faintStarAngularScale = sextantField * StarBillboardSizing.CalculateFaintStarAngularScale(useTelescopeSprites, fovMultiplier);
        var planetAngularScale = sextantField * StarBillboardSizing.CalculatePlanetAngularScale(useTelescopeSprites, fovMultiplier);
        var drawnCount = 0;
        skyAir = SkyAirReader.Read(clientApi);
        fogOpacity = SkyWeather.FogOpacity(skyAir);
        var smallestDrawnSize = double.MaxValue;
        var largestDrawnSize = 0.0;
        var modelMatrixBuffer = new float[16];

        UpdateMeteorStreakMesh(clientApi, meteorStreaks);
        UpdateCometMeshes(clientApi, visibleComets, planetAngularScale);

        render.GlToggleBlend(true, EnumBlendMode.Glow);
        render.GlDisableCullFace();
        render.GLDisableDepthTest();
        render.GLDepthMask(false);

        try
        {
            shader.Use();
            shader.Uniform("skyShaded", 0);
            shader.RgbaAmbientIn = ColorUtil.WhiteRgbVec;

            // Nothing this pass draws is inside the weather. The standard shader mixes every
            // fragment towards the scene's fog colour by `getFogLevel`, which for geometry forty
            // blocks out is `fogMin` plus a distance term -- so a mod that raises either after
            // sunset does not tint the sky, it replaces it. That is what a player saw as deep-sky
            // plates with "broken transparency": with fog saturated, an alpha-blended plate is a
            // flat rectangle of fog colour, the additive passes lay the same colour over the whole
            // eyepiece, and no photograph survives either.
            //
            // The sky already answers to darkness, moonlight and its own horizon fade for how
            // brightly it draws. Scene fog has no further say, and taking it out costs the vanilla
            // sky only the slight tint it was picking up at forty blocks.
            shader.RgbaFogIn = NoFog;
            shader.ExtraGlow = 0;
            shader.FogMinIn = 0f;
            shader.FogDensityIn = 0f;
            shader.DontWarpVertices = 0;
            shader.AddRenderFlags = 0;
            shader.ExtraZOffset = 0f;
            shader.NormalShaded = 0;
            shader.OverlayOpacity = 0f;
            shader.ExtraGodray = 1f / 3f;
            shader.AlphaTest = 0.01f;
            shader.ViewMatrix = render.CameraMatrixOriginf;
            shader.ProjectionMatrix = render.CurrentProjectionMatrix;

            // The band goes down before anything else: it is the sky the stars are seen against,
            // and drawing it after them would be drawing a haze over the top of them.
            RenderMilkyWay(clientApi, shader, milkyWay, modelMatrixBuffer);

            // Each path is switched independently so a player can answer "which one costs me?" in
            // one session, without a rebuild. Everything else keeps drawing.
            if (SkyRenderPaths.IsEnabled(SkyRenderPath.Stars))
            {
                EnsureStarMeshes(
                    clientApi,
                    visibleStars,
                    visiblePlanets,
                    visibleDeepSkyObjects,
                    brightStarAngularScale,
                    faintStarAngularScale,
                    planetAngularScale,
                    useTelescopeSprites,
                    fovMultiplier,
                    naturalDarkness);

                // Additive blending makes draw order between these irrelevant, which is what lets a
                // star's glow and its core sit in different meshes.
                drawnCount += DrawBillboardBatch(clientApi, shader, brightStarMesh, BrightStarBillboards.Count, brightStarTextureId, starResidualRotation, modelMatrixBuffer, fogOpacity);
                drawnCount += DrawBillboardBatch(clientApi, shader, faintStarMesh, FaintStarBillboards.Count, dimStarTextureId, starResidualRotation, modelMatrixBuffer, fogOpacity);
                drawnCount += DrawBillboardBatch(clientApi, shader, planetMesh, PlanetBillboards.Count, planetTextureId, starResidualRotation, modelMatrixBuffer, SkyAtmospherePolicy.ServerEnabled ? SkyAtmosphere.WeatherOpacity(skyAir) : fogOpacity);

                for (var index = 0; index < visibleStars.Count; index++)
                {
                    var size = StarBillboardSizing.CalculateCoreDiameterPixels(visibleStars[index].Size);
                    smallestDrawnSize = Math.Min(smallestDrawnSize, size);
                    largestDrawnSize = Math.Max(largestDrawnSize, size);
                }
            }

            if (visibleDeepSkyObjects.Count > 0 && SkyRenderPaths.IsEnabled(SkyRenderPath.DeepSky))
            {
                // The telescope photographs are foreground plates on the same additive glow pass as
                // the catalog stars. Glow ignores black RGB, so baked sky in the PNG does not darken
                // the background; per-vertex edge alpha and zoom reveal handle the rectangular bounds.
                EnsureDeepSkyPlateMeshes(clientApi, visibleDeepSkyObjects);
                foreach (var deepSkyObject in visibleDeepSkyObjects)
                {
                    var textureId = ResolveDeepSkyTexture(clientApi, deepSkyObject);
                    if (textureId != 0)
                    {
                        RenderDeepSkyQuad(
                            clientApi,
                            shader,
                            deepSkyObject,
                            textureId,
                            deepSkyResidualRotation,
                            fovMultiplier,
                            naturalDarkness,
                            modelMatrixBuffer);
                    }
                }
            }

            EnsurePlanetDiscMeshes(clientApi, planetDiscs);
            if (planetDiscs.Count > 0 && SkyRenderPaths.IsEnabled(SkyRenderPath.Stars))
            {
                // Alpha blended and drawn last of the sky's own objects: a planet's disc is opaque
                // where its globe is, so it should hide the stars behind it rather than glow over
                // them -- and a moon crossing in front of its parent should hide that.
                render.GlToggleBlend(true, EnumBlendMode.Standard);
                for (var index = 0; index < planetDiscs.Count; index++)
                {
                    var textureId = ResolvePlanetDiscTexture(clientApi, planetDiscs[index]);
                    if (textureId != 0)
                    {
                        RenderPlanetDisc(clientApi, shader, planetDiscs[index], textureId, planetDiscResidualRotation, modelMatrixBuffer);
                        drawnCount++;
                    }
                }

                render.GlToggleBlend(true, EnumBlendMode.Glow);
            }

            if (skyMarkTextureId != 0 && constellationLines.Count > 0 && SkyRenderPaths.IsEnabled(SkyRenderPath.Constellations))
            {
                // One mesh, one draw call. The lines are overlay marks, not sky objects: their width
                // follows the star scale so a line holds its thickness on screen at any
                // magnification, which is why the scale is part of the mesh's rebuild key.
                EnsureConstellationLineMesh(clientApi, constellationLines, starAngularScale);
                RenderConstellationLines(clientApi, shader, starResidualRotation, modelMatrixBuffer);
            }

            if (meteorStreakMesh is not null && meteorStreaks.Count > 0 && skyMarkTextureId != 0 && SkyRenderPaths.IsEnabled(SkyRenderPath.Meteors))
            {
                RenderMeteorStreaks(clientApi, shader, modelMatrixBuffer);
            }

            if (visibleComets.Count > 0 && SkyRenderPaths.IsEnabled(SkyRenderPath.Comets))
            {
                // No residual rotation: unlike the star and planet batches, a comet is projected
                // fresh every frame at the sidereal angle being drawn, so it is already where it
                // belongs. Rotating it again would carry it off the sky by however far the cached
                // star mesh had fallen behind — and the tail, built in the same place, with it.
                drawnCount += DrawBillboardBatch(
                    clientApi,
                    shader,
                    cometMesh,
                    CometBillboards.Count,
                    planetTextureId,
                    Matrix4.Identity,
                    modelMatrixBuffer,
                    fogOpacity);
                RenderCometTails(clientApi, shader, modelMatrixBuffer);
            }
        }
        finally
        {
            shader.Stop();
            render.GLDepthMask(true);
            render.GlToggleBlend(false, EnumBlendMode.Glow);
            render.GlEnableCullFace();
            render.GLEnableDepthTest();
        }

        if (Metrics.TryTakeReport(deltaTime, SkyDrawLogIntervalSeconds, out var report))
        {
            // Cost first, because that is the question anyone reading this log is asking. Draw calls
            // and uploads are counted at the GL call, so they stay honest as paths are batched.
            clientApi.Logger.VerboseDebug(
                "AstraTerra sky cost: frames={0}; ms/frame={1:0.00} (peak {2:0.00}); drawCalls/frame={3:0} (peak {4}); meshUploads={5}; meshUpdates={6}; paths={7}",
                report.Frames,
                report.AverageMilliseconds,
                report.PeakMilliseconds,
                report.AverageDrawCalls,
                report.PeakDrawCalls,
                report.MeshUploads,
                report.MeshUpdates,
                SkyRenderPaths.Describe());
            clientApi.Logger.VerboseDebug(
                "AstraTerra sky draw: pass=sunMoon3D; visible={0}; planets={7}; sprites={1}; constellationLines={2} (batched={8}/{9} in 1 draw); daylight={3:0.00}; forceDaylight={4}; azimuth={5:0.0}; altitude={6:0.0}; milkyWayAlpha={10:0.000}",
                visibleStars.Count,
                drawnCount,
                constellationLines.Count,
                daylight,
                forceDaylight,
                CelestialMath.NormalizeDegrees(ToDegrees(yaw)),
                Math.Clamp(SkyBodyModel.GetCameraAltitudeDeg(pitch), -89.0, 89.0),
                visiblePlanets.Count,
                constellationLineMeshDrawnCount,
                constellationLineMeshCapacity,
                milkyWay.Alpha);
            if (visiblePlanets.Count > 0)
            {
                clientApi.Logger.VerboseDebug(
                    "AstraTerra planet draw: {0}",
                    string.Join(
                        "; ",
                        visiblePlanets.Select(planet =>
                            $"{planet.DisplayName} mag={planet.VisualMagnitude:0.0} alt={planet.AltitudeDeg:0.0} az={planet.AzimuthDeg:0.0}")));
            }
            if (visibleDeepSkyObjects.Count > 0)
            {
                clientApi.Logger.VerboseDebug(
                    "AstraTerra telescope deep-sky draw: visible={0}",
                    visibleDeepSkyObjects.Count);
            }
            clientApi.Logger.VerboseDebug(
                "AstraTerra sky size: minConfigured={0:0.0}px; scale={1:0.0}; maxConfigured={2:0.0}px; drawnSizeRange={3:0.0}-{4:0.0}px; telescopeSprites={5}",
                StarBillboardSizing.MinimumCoreDiameterPixels,
                StarBillboardSizing.ProjectedSizeScale,
                StarBillboardSizing.MaximumCoreDiameterPixels,
                drawnCount == 0 ? 0 : smallestDrawnSize,
                largestDrawnSize,
                useTelescopeSprites);
            if (strongestMeteorReading is not null || meteorStreaks.Count > 0)
            {
                clientApi.Logger.VerboseDebug(
                    "AstraTerra meteor shower: strongest={0}; rate={1:0.0}/h; radiantAz={2:0.0}; radiantAlt={3:0.0}; activeStreaks={4}",
                    strongestMeteorReading?.Shower.DisplayName ?? "none",
                    strongestMeteorReading?.ObservedHourlyRate ?? 0.0,
                    strongestMeteorReading?.AzimuthDeg ?? 0.0,
                    strongestMeteorReading?.AltitudeDeg ?? 0.0,
                    meteorStreaks.Count);
            }
        }
    }

    /// <summary>
    /// Rebuilds the star and planet batches when the projection behind them has moved, or when the
    /// scope changes how large a sprite should be.
    /// </summary>
    /// <remarks>
    /// Colour rides on the vertices here, where it used to be a per-star pair of uniforms. That is
    /// what allows one draw call per sprite, and it is also a small change in how a star is shaded:
    /// the old path passed the tint as both <c>RgbaTint</c> and <c>RgbaLightIn</c>, so the shader
    /// applied it twice, once directly and once through its light mix. The batch applies it once.
    /// Star colours therefore read slightly more saturated than before — a look change to be judged
    /// by eye, not a correctness one.
    /// </remarks>
    /// <summary>
    /// Collects the globes standing between the observer and the star field this frame.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The moon and the near bodies are all of them. The moon is worked out here rather than read
    /// from the pass that draws it, because that pass runs after this one and because the disc is
    /// the same disc whoever draws it: Vintage Story's own picture and this mod's portrait sit in
    /// the same place and are the same width. Which of the two it is only decides whose clock the
    /// moon is read on, and <see cref="MoonDiscRenderer.HidesVanillaMoon"/> answers that.
    /// </para>
    /// <para>
    /// The sun is left out. Stars are only drawn once the sky is properly dark, by which time the
    /// sun is well under, and a disc that bright would want its glow accounted for rather than a
    /// hard edge.
    /// </para>
    /// </remarks>
    private static void GatherOccultingDiscs(IGameCalendar calendar, Vec3d observerPos, double longitude)
    {
        OccultingDiscs.Clear();

        // Placed by the near-body pass on its last frame, which is the only frame it has had.
        var nearBodies = SkyDiscsInFront.NearBodies;
        for (var index = 0; index < nearBodies.Count; index++)
        {
            OccultingDiscs.Add(nearBodies[index]);
        }

        // A world that is itself a moon has none of its own: the near bodies are that sky.
        if (NearBodyRenderer.HidesVanillaMoon)
        {
            return;
        }

        var moonTotalDays = LocalMoonTime.MoonTotalDays(
            calendar.TotalDays,
            longitude,
            astraTerraDrawsTheMoon: MoonDiscRenderer.HidesVanillaMoon);
        var moonPosition = calendar.GetMoonPosition(observerPos, moonTotalDays).Clone().Normalize();

        // Below the cutoff nothing is drawn, and nothing drawn hides nothing. Its own radius counts
        // towards clearing the horizon, exactly as it does in the pass that draws it.
        var altitudeSine = moonPosition.Y + Math.Sin(MoonDiscModel.AngularDiameterDeg * 0.5 * Math.PI / 180.0);
        if (altitudeSine < Math.Sin(MoonDiscModel.HorizonCutoffDeg * Math.PI / 180.0))
        {
            return;
        }

        OccultingDiscs.Add(new SkyOccultingDisc(
            new SkyDirection(moonPosition.X, moonPosition.Y, moonPosition.Z),
            MoonDiscModel.AngularDiameterDeg));
    }

    private static void EnsureStarMeshes(
        ICoreClientAPI clientApi,
        IReadOnlyList<RenderedStar> visibleStars,
        IReadOnlyList<RenderedPlanet> visiblePlanets,
        IReadOnlyList<RenderedDeepSkyObject> visibleDeepSkyObjects,
        float brightStarAngularScale,
        float faintStarAngularScale,
        float planetAngularScale,
        bool useTelescopeSprites,
        float fovMultiplier,
        double naturalDarkness)
    {
        var plateSignature = DeepSkyPlateVisibility.GetSignature(visibleDeepSkyObjects, fovMultiplier, naturalDarkness);
        var discSignature = DiscWidthByPlanetId.Count;
        var occulterSignature = SkyDiscOcclusion.GetSignature(OccultingDiscs);
        if (!starMeshesDirty &&
            discSignature == cachedStarMeshDiscSignature &&
            Math.Abs(brightStarAngularScale - cachedStarMeshAngularScale) < 1e-6f &&
            useTelescopeSprites == cachedStarMeshScoped &&
            plateSignature == cachedStarMeshPlateSignature &&
            occulterSignature == cachedStarMeshOcculterSignature)
        {
            return;
        }

        BrightStarBillboards.Clear();
        FaintStarBillboards.Clear();
        PlanetBillboards.Clear();

        // A plate is a photograph with its own stars already in it. Where one is drawn, the catalog
        // gives way to it rather than laying a second set of stars over the first at a different
        // scale. Reduced once here, not once per star.
        DeepSkyPlateVisibility.BuildFields(visibleDeepSkyObjects, fovMultiplier, naturalDarkness, PlateFields);

        // Same reduction, for the globes in front rather than the photographs over: a star behind
        // the moon or behind a near body is not drawn at all, because nothing in this pass writes
        // depth and a disc drawn afterwards at anything short of full opacity would let it back
        // through.
        SkyDiscOcclusion.BuildFields(OccultingDiscs, OccultingFields);

        for (var index = 0; index < visibleStars.Count; index++)
        {
            var star = visibleStars[index];
            var isFaint = star.VisualMagnitude > FaintStarMagnitudeThreshold;
            var sizePixels = StarBillboardSizing.CalculateCoreDiameterPixels(star.Size);
            var plateFactor = DeepSkyPlateVisibility.GetStarBrightnessFactor(
                PlateFields,
                star.DirectionX,
                star.DirectionY,
                star.DirectionZ);
            var behindGlobe = SkyDiscOcclusion.GetStarVisibilityFactor(
                OccultingFields,
                star.DirectionX,
                star.DirectionY,
                star.DirectionZ);
            if (behindGlobe <= 0.0)
            {
                continue;
            }

            var alpha = (float)Math.Clamp(star.Brightness * plateFactor * behindGlobe, 0.0, 1.0);
            var (red, green, blue) = ColorFromTemperature(star.ColorTemperatureK);
            var target = isFaint ? FaintStarBillboards : BrightStarBillboards;
            var starAngularScale = isFaint ? faintStarAngularScale : brightStarAngularScale;

            var outerAlpha = StarGlowMaxAlpha * alpha * alpha;
            if (!isFaint && outerAlpha > 0.005f)
            {
                var glowSize = StarBillboardSizing.CalculateGlowDiameterPixels(sizePixels, alpha);
                BrightStarBillboards.Add(Billboard(star.Body, glowSize, starAngularScale, red, green, blue, outerAlpha));
            }

            target.Add(Billboard(star.Body, sizePixels, starAngularScale, red, green, blue, alpha));
        }

        // Planets take the same billboard path as stars, never the faint sprite, and get a glow
        // scaled by brilliance rather than by the saturated star curve, so that Venus reads as the
        // brightest thing in the sky and Saturn does not.
        for (var index = 0; index < visiblePlanets.Count; index++)
        {
            var planet = visiblePlanets[index];
            var behindGlobe = SkyDiscOcclusion.GetStarVisibilityFactor(
                OccultingFields,
                planet.Body.DirectionX,
                planet.Body.DirectionY,
                planet.Body.DirectionZ);
            if (behindGlobe <= 0.0)
            {
                continue;
            }

            // The air at the planet's altitude: dimmer and redder low down, veiled more by day. The
            // weather is left to the batch's uniform, so a passing cloud does not rebuild the mesh.
            var look = SkyAtmospherePolicy.ServerEnabled
                ? SkyAtmosphere.LookAt(planet.AltitudeDeg, new SkyAir(1.0 - naturalDarkness, 0.0, 1.0))
                : AtmosphereLook.None;
            var alpha = (float)Math.Clamp(planet.Brightness * behindGlobe * look.Opacity, 0.0, 1.0);
            var tintR = planet.TintR * look.Red;
            var tintG = planet.TintG * look.Green;
            var tintB = planet.TintB * look.Blue;
            var brilliance = (float)Math.Clamp(planet.Brilliance, 0.0, 1.0);
            var sizePixels = StarBillboardSizing.CalculateCoreDiameterPixels(planet.Size);

            // A planet the scope has resolved is drawn from its own photograph, so both parts of the
            // point-light sprite have to get out of its way. Keeping even the Gaussian halo behind
            // the alpha-blended photograph lets light through its antialiased edge; because the two
            // meshes have independent projection caches, that light shimmers as the sky turns.
            if (DiscWidthByPlanetId.ContainsKey(planet.Id))
            {
                continue;
            }

            var glowAlpha = PlanetGlowMaxAlpha * alpha * brilliance;
            if (glowAlpha > 0.005f)
            {
                var glowSize = sizePixels * (1f + (PlanetGlowSizeRange * brilliance));
                PlanetBillboards.Add(Billboard(planet.Body, glowSize, planetAngularScale, tintR, tintG, tintB, glowAlpha));
            }

            PlanetBillboards.Add(Billboard(planet.Body, sizePixels, planetAngularScale, tintR, tintG, tintB, alpha));
        }

        UploadBillboardBatch(clientApi, BrightStarBillboards, ref brightStarMesh, ref brightStarMeshCapacity, ref brightStarMeshData);
        UploadBillboardBatch(clientApi, FaintStarBillboards, ref faintStarMesh, ref faintStarMeshCapacity, ref faintStarMeshData);
        UploadBillboardBatch(clientApi, PlanetBillboards, ref planetMesh, ref planetMeshCapacity, ref planetMeshData);

        starMeshesDirty = false;
        cachedStarMeshAngularScale = brightStarAngularScale;
        cachedStarMeshScoped = useTelescopeSprites;
        cachedStarMeshPlateSignature = plateSignature;
        cachedStarMeshDiscSignature = discSignature;
        cachedStarMeshOcculterSignature = occulterSignature;
    }

    private static SkyBillboard Billboard(
        RenderedBody body,
        float sizePixels,
        float angularScale,
        float red,
        float green,
        float blue,
        float alpha)
    {
        var angularSizeDeg = Math.Clamp(sizePixels * StarAngularSizePerPixelDeg * angularScale, 0.001f, 2.0f);
        return new SkyBillboard(
            body.DirectionX,
            body.DirectionY,
            body.DirectionZ,
            angularSizeDeg,
            ColorUtil.ColorFromRgba(ToColorByte(red), ToColorByte(green), ToColorByte(blue), ToColorByte(alpha)));
    }

    private static void UploadBillboardBatch(
        ICoreClientAPI clientApi,
        IReadOnlyList<SkyBillboard> billboards,
        ref MeshRef? mesh,
        ref int capacity,
        ref MeshData? meshData)
    {
        if (billboards.Count == 0)
        {
            return;
        }

        var required = SkyBillboardMeshBuilder.GetCapacityFor(billboards.Count);
        meshData = SkyBillboardMeshBuilder.Build(billboards, SkyDistance, Math.Max(required, capacity), meshData);
        if (mesh is null || required > capacity)
        {
            mesh?.Dispose();
            mesh = UploadMesh(clientApi, meshData);
            capacity = Math.Max(required, capacity);
        }
        else
        {
            UpdateMesh(clientApi, mesh, meshData);
        }
    }

    /// <summary>
    /// The model matrix for sky geometry: the eye-height origin every sky pass uses, with the sky's
    /// residual turn since the mesh was built applied first, about the observer rather than about
    /// the world origin.
    /// </summary>
    private static Matrix4 BuildSkyModelMatrix(ICoreClientAPI clientApi, Matrix4 residualRotation)
    {
        var entity = clientApi.World.Player.Entity;
        var verticalOrigin = (float)entity.LocalEyePos.Y
            - ((float)entity.Pos.Y - clientApi.World.SeaLevel) / 10000f;

        // Rotate, then translate: these are row-vector matrices, so the left operand acts first.
        return residualRotation * Matrix4.CreateTranslation(0f, verticalOrigin, 0f);
    }

    /// <summary>Draws one batch, and reports how many sprites it carried.</summary>
    private static int DrawBillboardBatch(
        ICoreClientAPI clientApi,
        IStandardShaderProgram shader,
        MeshRef? mesh,
        int count,
        int textureId,
        Matrix4 residualRotation,
        float[] modelMatrixBuffer,
        float alpha = 1f)
    {
        if (mesh is null || count == 0 || textureId == 0)
        {
            return 0;
        }

        var modelMatrix = BuildSkyModelMatrix(clientApi, residualRotation);

        ((IShaderProgram)shader).Uniform("skyShaded", 0);
        shader.RgbaTint = alpha >= 1f ? ColorUtil.WhiteArgbVec : Set(ScratchTint, 1f, 1f, 1f, alpha);
        shader.RgbaLightIn = ColorUtil.WhiteArgbVec;
        shader.Tex2D = textureId;
        CopyToFloatArray(modelMatrix, modelMatrixBuffer);
        ((IShaderProgram)shader).UniformMatrix("modelMatrix", modelMatrixBuffer);
        DrawMesh(clientApi, mesh);
        ((IShaderProgram)shader).Uniform("skyShaded", 0);

        return count;
    }

    private static int ToColorByte(float channel) => (int)Math.Round(Math.Clamp(channel, 0f, 1f) * 255f);

    /// <summary>
    /// Rebuilds the batched line mesh when the lines themselves change, or when the scope changes how
    /// wide a line should draw.
    /// </summary>
    private static void EnsureConstellationLineMesh(
        ICoreClientAPI clientApi,
        IReadOnlyList<SkyConstellationLine> lines,
        float angularScale)
    {
        var widthDeg = ConstellationLineWidthDeg * angularScale;
        if (constellationLineMesh is not null &&
            ReferenceEquals(lines, constellationLineMeshLines) &&
            Math.Abs(widthDeg - constellationLineMeshWidthDeg) < 1e-6f)
        {
            return;
        }

        var capacity = ConstellationLineMeshBuilder.GetCapacityFor(lines.Count);
        var meshData = ConstellationLineMeshBuilder.Build(
            lines,
            SkyDistance,
            widthDeg,
            ConstellationLineEndGapDeg * angularScale,
            capacity);

        // Vintage Story sizes a mesh's buffers on the first upload and never grows them, so a batch
        // that has outgrown its allocation needs a fresh mesh rather than an update into the old one.
        if (constellationLineMesh is null || capacity > constellationLineMeshCapacity)
        {
            constellationLineMesh?.Dispose();
            constellationLineMesh = UploadMesh(clientApi, meshData);
            constellationLineMeshCapacity = capacity;
        }
        else
        {
            UpdateMesh(clientApi, constellationLineMesh, meshData);
        }

        constellationLineMeshLines = lines;
        constellationLineMeshWidthDeg = widthDeg;
        constellationLineMeshDrawnCount = Math.Min(lines.Count, capacity);
    }

    private static void RenderConstellationLines(
        ICoreClientAPI clientApi,
        IStandardShaderProgram shader,
        Matrix4 residualRotation,
        float[] modelMatrixBuffer)
    {
        if (constellationLineMesh is null)
        {
            return;
        }

        // The lines are built from the cached star positions, so they turn with them or they would
        // walk off their stars.
        var modelMatrix = BuildSkyModelMatrix(clientApi, residualRotation);

        // The tint that used to be a per-dot uniform now rides on the vertices.
        ((IShaderProgram)shader).Uniform("skyShaded", 0);
        shader.RgbaTint = ColorUtil.WhiteArgbVec;
        shader.RgbaLightIn = ColorUtil.WhiteArgbVec;
        shader.Tex2D = skyMarkTextureId;
        CopyToFloatArray(modelMatrix, modelMatrixBuffer);
        ((IShaderProgram)shader).UniformMatrix("modelMatrix", modelMatrixBuffer);
        DrawMesh(clientApi, constellationLineMesh);
        ((IShaderProgram)shader).Uniform("skyShaded", 0);
    }

    private static void UpdateMeteorStreakMesh(
        ICoreClientAPI clientApi,
        IReadOnlyList<RenderedMeteorStreak> meteorStreaks)
    {
        if (meteorStreaks.Count == 0)
        {
            return;
        }

        var meshData = MeteorStreakMeshBuilder.Build(meteorStreaks, MeteorSkyDistance);
        if (meteorStreakMesh is null)
        {
            meteorStreakMesh = UploadMesh(clientApi, meshData);
        }
        else
        {
            UpdateMesh(clientApi, meteorStreakMesh, meshData);
        }
    }

    private static void RenderMeteorStreaks(
        ICoreClientAPI clientApi,
        IStandardShaderProgram shader,
        float[] modelMatrixBuffer)
    {
        if (meteorStreakMesh is null)
        {
            return;
        }

        var entity = clientApi.World.Player.Entity;
        var verticalOrigin = (float)entity.LocalEyePos.Y
            - ((float)entity.Pos.Y - clientApi.World.SeaLevel) / 10000f;
        var modelMatrix = Matrix4.CreateTranslation(0f, verticalOrigin, 0f);

        ((IShaderProgram)shader).Uniform("skyShaded", 0);
        shader.RgbaTint = fogOpacity >= 1f ? ColorUtil.WhiteArgbVec : Set(ScratchTint, 1f, 1f, 1f, fogOpacity);
        shader.RgbaLightIn = ColorUtil.WhiteArgbVec;
        shader.Tex2D = skyMarkTextureId;
        CopyToFloatArray(modelMatrix, modelMatrixBuffer);
        ((IShaderProgram)shader).UniformMatrix("modelMatrix", modelMatrixBuffer);
        DrawMesh(clientApi, meteorStreakMesh);
        ((IShaderProgram)shader).Uniform("skyShaded", 0);
    }

    /// <summary>
    /// Rebuilds both halves of every comet — the coma billboards and the one batched tail mesh —
    /// from scratch each frame.
    /// </summary>
    /// <remarks>
    /// The stars are cached and rotated because there are five thousand of them. There are never
    /// more than a handful of comets, so the cache would buy nothing and cost the one thing that
    /// matters here: the coma and its tail are built from the same projection in the same place, and
    /// so cannot drift apart.
    /// </remarks>
    private static void UpdateCometMeshes(
        ICoreClientAPI clientApi,
        IReadOnlyList<RenderedComet> comets,
        float angularScale)
    {
        CometBillboards.Clear();
        if (comets.Count == 0)
        {
            return;
        }

        foreach (var comet in comets)
        {
            // Prominence rides on top of brightness so an apparition fades in and out over its weeks
            // rather than appearing at full strength the moment it clears the horizon.
            var alpha = (float)Math.Clamp(comet.Brightness * comet.Prominence, 0.0, 1.0);
            if (alpha <= 0.002f)
            {
                continue;
            }

            var prominence = (float)Math.Clamp(comet.Prominence, 0.0, 1.0);
            var sizePixels = StarBillboardSizing.CalculateCoreDiameterPixels(comet.Size);
            var glowAlpha = CometGlowMaxAlpha * alpha;
            if (glowAlpha > 0.005f)
            {
                var glowSize = sizePixels * (1f + (CometGlowSizeRange * prominence));
                CometBillboards.Add(Billboard(comet.Body, glowSize, angularScale, comet.TintR, comet.TintG, comet.TintB, glowAlpha));
            }

            CometBillboards.Add(Billboard(comet.Body, sizePixels, angularScale, comet.TintR, comet.TintG, comet.TintB, alpha));
        }

        UploadBillboardBatch(clientApi, CometBillboards, ref cometMesh, ref cometMeshCapacity, ref cometMeshData);

        var meshData = CometTailMeshBuilder.Build(comets, CometSkyDistance);
        if (cometTailMesh is null)
        {
            cometTailMesh = UploadMesh(clientApi, meshData);
        }
        else
        {
            UpdateMesh(clientApi, cometTailMesh, meshData);
        }
    }

    private static void RenderCometTails(
        ICoreClientAPI clientApi,
        IStandardShaderProgram shader,
        float[] modelMatrixBuffer)
    {
        if (cometTailMesh is null || skyMarkTextureId == 0)
        {
            return;
        }

        var modelMatrix = BuildSkyModelMatrix(clientApi, Matrix4.Identity);

        ((IShaderProgram)shader).Uniform("skyShaded", 0);
        shader.RgbaTint = fogOpacity >= 1f ? ColorUtil.WhiteArgbVec : Set(ScratchTint, 1f, 1f, 1f, fogOpacity);
        shader.RgbaLightIn = ColorUtil.WhiteArgbVec;
        shader.Tex2D = skyMarkTextureId;
        CopyToFloatArray(modelMatrix, modelMatrixBuffer);
        ((IShaderProgram)shader).UniformMatrix("modelMatrix", modelMatrixBuffer);
        DrawMesh(clientApi, cometTailMesh);
        ((IShaderProgram)shader).Uniform("skyShaded", 0);
    }

    /// <summary>What the band needs at draw time: how strongly it draws, and how far the sky has turned since its mesh was built.</summary>
    private readonly record struct MilkyWayDraw(float Alpha, Matrix4 ResidualRotation);

    /// <summary>
    /// Gets the band's mesh and texture ready, and works out the turn its cached geometry still owes
    /// the current sky.
    /// </summary>
    /// <remarks>
    /// Rebuilt on the same terms as the star batches and carried forward the same way, just at a
    /// coarser threshold: the geometry is a bare sphere, so the only thing a rebuild decides is
    /// where the band meets the horizon.
    /// </remarks>
    private static MilkyWayDraw PrepareMilkyWay(
        ICoreClientAPI clientApi,
        float alpha,
        double latitudeDeg,
        double localSiderealDeg)
    {
        if (alpha <= 0f)
        {
            return new MilkyWayDraw(0f, Matrix4.Identity);
        }

        EnsureMilkyWayTexture(clientApi);
        if (milkyWayTexture is null)
        {
            return new MilkyWayDraw(0f, Matrix4.Identity);
        }

        var siderealDelta = CelestialMath.ShortestAngularDistanceDegrees(cachedMilkyWaySiderealDeg, localSiderealDeg);
        var stale = milkyWayMesh is null ||
            !double.IsFinite(cachedMilkyWayLatitudeDeg) ||
            Math.Abs(latitudeDeg - cachedMilkyWayLatitudeDeg) > MilkyWayRefreshThresholdDeg ||
            !double.IsFinite(siderealDelta) ||
            Math.Abs(siderealDelta) > MilkyWayRefreshThresholdDeg;
        if (stale)
        {
            var meshData = MilkyWayBandMeshBuilder.Build(
                MilkyWayRenderModel.ProjectBand(latitudeDeg, localSiderealDeg),
                MilkyWaySkyDistance);
            if (milkyWayMesh is null)
            {
                milkyWayMesh = UploadMesh(clientApi, meshData);
            }
            else
            {
                UpdateMesh(clientApi, milkyWayMesh, meshData);
            }

            cachedMilkyWayLatitudeDeg = latitudeDeg;
            cachedMilkyWaySiderealDeg = localSiderealDeg;
            siderealDelta = 0.0;
        }

        return new MilkyWayDraw(alpha, SkyResidualRotation.Build(cachedMilkyWayLatitudeDeg, siderealDelta));
    }

    private static void RenderMilkyWay(
        ICoreClientAPI clientApi,
        IStandardShaderProgram shader,
        MilkyWayDraw milkyWay,
        float[] modelMatrixBuffer)
    {
        if (milkyWayMesh is null || milkyWayTexture is null || milkyWay.Alpha <= 0f)
        {
            return;
        }

        var modelMatrix = BuildSkyModelMatrix(clientApi, milkyWay.ResidualRotation);

        // White tint carrying only the alpha: the glow map holds the band's own colour, from the
        // amber of the reddened bulge to the neutral outer arms, and a tint would push all of it the
        // same way. How far the band has set is on the vertices instead.
        ((IShaderProgram)shader).Uniform("skyShaded", 0);
        shader.RgbaTint = Set(ScratchTint, 1f, 1f, 1f, milkyWay.Alpha * fogOpacity);
        shader.RgbaLightIn = ColorUtil.WhiteArgbVec;
        shader.Tex2D = milkyWayTexture.TextureId;
        CopyToFloatArray(modelMatrix, modelMatrixBuffer);
        ((IShaderProgram)shader).UniformMatrix("modelMatrix", modelMatrixBuffer);
        DrawMesh(clientApi, milkyWayMesh);
        ((IShaderProgram)shader).Uniform("skyShaded", 0);
    }

    /// <summary>
    /// Rebuilds the plate geometry, once per projection rather than once per frame.
    /// </summary>
    /// <remarks>
    /// A plate is a fixed photograph on a sky that only turns, so its mesh is worth exactly as much
    /// on the next frame as it was on this one, and <see cref="SkyResidualRotation"/> carries the
    /// turn between rebuilds the same way it does for the star batches.
    /// <para>
    /// One mesh per plate rather than one shared between them, because the shared buffer had to be
    /// rewritten between every pair of draws: the driver cannot overlap a write to a buffer with the
    /// read it is about to serve, so forty plates meant forty stalls in a row. Held apart, a frame
    /// that changes nothing writes nothing.
    /// </para>
    /// </remarks>
    /// <summary>
    /// Places the bodies the scope resolves, on the same refresh threshold as the plates: a disc a
    /// tenth of a degree wide has not moved meaningfully in the twelve seconds of world time the
    /// threshold is worth, and what it does in between, the residual rotation carries.
    /// </summary>
    private static void EnsureProjectedPlanetDiscs(
        bool scoped,
        double totalDays,
        int daysPerYear,
        double latitudeDeg,
        double localSiderealDeg,
        double brightnessBias,
        SkyDirection sunDirection)
    {
        // Planets ride the star path, so switching the stars off takes their discs with them, as
        // it already takes the sprites that stood in for them.
        var model = scoped && SkyRenderPaths.IsEnabled(SkyRenderPath.Stars)
            ? ResolvePlanetDiscModel(daysPerYear)
            : null;
        if (model is null || model.Count == 0)
        {
            if (ProjectedPlanetDiscs.Count > 0)
            {
                ProjectedPlanetDiscs.Clear();
                DiscWidthByPlanetId.Clear();
                starMeshesDirty = true;
                planetDiscMeshesDirty = true;
            }

            cachedPlanetDiscLatitudeDeg = double.NaN;
            cachedPlanetDiscSiderealDeg = double.NaN;
            return;
        }

        if (!double.IsNaN(cachedPlanetDiscLatitudeDeg) &&
            Math.Abs(latitudeDeg - cachedPlanetDiscLatitudeDeg) < StarRefreshThresholdDeg &&
            Math.Abs(CelestialMath.ShortestAngularDistanceDegrees(cachedPlanetDiscSiderealDeg, localSiderealDeg)) < StarRefreshThresholdDeg)
        {
            return;
        }

        model.Place(totalDays, latitudeDeg, localSiderealDeg, brightnessBias, sunDirection, ProjectedPlanetDiscs);
        cachedPlanetDiscLatitudeDeg = latitudeDeg;
        cachedPlanetDiscSiderealDeg = localSiderealDeg;
        planetDiscMeshesDirty = true;

        // The star pass reads this to know which planets have stopped being points of light. It is
        // rebuilt here rather than there because only this pass knows how wide a disc came out.
        DiscWidthByPlanetId.Clear();
        for (var index = 0; index < ProjectedPlanetDiscs.Count; index++)
        {
            var disc = ProjectedPlanetDiscs[index];
            if (disc.ParentId is null)
            {
                DiscWidthByPlanetId[disc.Id] = disc.AngularWidthDeg;
            }
        }

        starMeshesDirty = true;
    }

    private static void EnsurePlanetDiscMeshes(
        ICoreClientAPI clientApi,
        IReadOnlyList<RenderedPlanetDisc> discs)
    {
        if (!planetDiscMeshesDirty)
        {
            return;
        }

        planetDiscMeshesDirty = false;
        for (var index = 0; index < discs.Count; index++)
        {
            var disc = discs[index];

            // Far fewer subdivisions than a plate needs: a plate spans degrees and has to follow the
            // sphere, while a disc is a tenth of one, over which the sky is flat.
            var meshData = DeepSkyQuadMeshBuilder.Build(disc.QuadCorners, SkyDistance, subdivisions: 2);
            if (PlanetDiscMeshes.TryGetValue(disc.Id, out var mesh))
            {
                UpdateMesh(clientApi, mesh, meshData);
            }
            else
            {
                PlanetDiscMeshes[disc.Id] = UploadMesh(clientApi, meshData);
            }
        }

        DropPlanetDiscMeshesFor(discs);
    }

    /// <summary>Releases the buffers of bodies that have set or gone behind their planet.</summary>
    private static void DropPlanetDiscMeshesFor(IReadOnlyList<RenderedPlanetDisc> discs)
    {
        if (PlanetDiscMeshes.Count == discs.Count)
        {
            return;
        }

        RetainedDiscIds.Clear();
        for (var index = 0; index < discs.Count; index++)
        {
            RetainedDiscIds.Add(discs[index].Id);
        }

        StaleDiscIds.Clear();
        foreach (var id in PlanetDiscMeshes.Keys)
        {
            if (!RetainedDiscIds.Contains(id))
            {
                StaleDiscIds.Add(id);
            }
        }

        for (var index = 0; index < StaleDiscIds.Count; index++)
        {
            PlanetDiscMeshes[StaleDiscIds[index]].Dispose();
            PlanetDiscMeshes.Remove(StaleDiscIds[index]);
        }
    }

    private static void RenderPlanetDisc(
        ICoreClientAPI clientApi,
        IStandardShaderProgram shader,
        RenderedPlanetDisc disc,
        int textureId,
        Matrix4 residualRotation,
        float[] modelMatrixBuffer)
    {
        if (!PlanetDiscMeshes.TryGetValue(disc.Id, out var discMesh))
        {
            return;
        }

        var modelMatrix = BuildSkyModelMatrix(clientApi, residualRotation);

        // The picture is the body's own colour, taken from a photograph of it, and the brightness
        // the sky hands over is the horizon fade and the daylight -- which is why it goes to alpha
        // rather than to the colour, so a planet low down thins out rather than dims to grey. The
        // only tint is the air's, judged at the middle of the picture.
        var look = SkyAtmospherePolicy.ServerEnabled
            ? SkyAtmosphere.LookAt(DiscAltitudeDeg(disc), skyAir)
            : AtmosphereLook.None;
        var alpha = (float)Math.Clamp(disc.Brightness * look.Opacity, 0.0, 1.0);
        var tint = Set(ScratchTint, look.Red, look.Green, look.Blue, alpha);

        ((IShaderProgram)shader).Uniform("skyShaded", 0);
        shader.RgbaTint = tint;
        shader.RgbaLightIn = Set(ScratchLight, 1f, 1f, 1f, 1f);
        shader.Tex2D = textureId;
        CopyToFloatArray(modelMatrix, modelMatrixBuffer);
        ((IShaderProgram)shader).UniformMatrix("modelMatrix", modelMatrixBuffer);
        DrawMesh(clientApi, discMesh);
    }

    /// <summary>The altitude of the middle of a disc's picture, for the air in front of it.</summary>
    private static double DiscAltitudeDeg(RenderedPlanetDisc disc)
    {
        double x = 0.0, y = 0.0, z = 0.0;
        for (var corner = 0; corner < disc.QuadCorners.Count; corner++)
        {
            x += disc.QuadCorners[corner].X;
            y += disc.QuadCorners[corner].Y;
            z += disc.QuadCorners[corner].Z;
        }

        var length = Math.Sqrt((x * x) + (y * y) + (z * z));
        return length > 1e-9 ? Math.Asin(Math.Clamp(y / length, -1.0, 1.0)) * 180.0 / Math.PI : 90.0;
    }

    private static int ResolvePlanetDiscTexture(ICoreClientAPI clientApi, RenderedPlanetDisc disc)
    {
        var texturePath = SolarSystemTextures.Resolve(
            disc.TexturePath,
            config?.GetSolarSystemArtStyle() ?? SolarSystemArtStyle.Pixel);
        if (TryGetDeepSkyTexture(clientApi, texturePath, out var textureId))
        {
            return textureId;
        }

        // Said once per body rather than per frame: through the eyepiece a body with no picture is
        // indistinguishable from one that has not risen.
        if (DiscsReportedWithoutTexture.Add(disc.Id))
        {
            clientApi.Logger.Warning(
                "AstraTerra is not drawing {0} ({1}): its texture could not be loaded ({2}).",
                disc.Id,
                disc.DisplayName,
                texturePath);
        }

        return 0;
    }

    private static void EnsureDeepSkyPlateMeshes(
        ICoreClientAPI clientApi,
        IReadOnlyList<RenderedDeepSkyObject> plates)
    {
        if (!deepSkyPlateMeshesDirty)
        {
            return;
        }

        deepSkyPlateMeshesDirty = false;
        for (var index = 0; index < plates.Count; index++)
        {
            var plate = plates[index];
            var meshData = DeepSkyQuadMeshBuilder.Build(plate.QuadCorners, SkyDistance);

            // Every plate subdivides to the same vertex and index count, so a mesh that already
            // exists is always the right size to be written over.
            if (DeepSkyPlateMeshes.TryGetValue(plate.Id, out var mesh))
            {
                UpdateMesh(clientApi, mesh, meshData);
            }
            else
            {
                DeepSkyPlateMeshes[plate.Id] = UploadMesh(clientApi, meshData);
            }
        }

        DropDeepSkyPlateMeshesFor(plates);
    }

    /// <summary>Releases the buffers of plates that have set, so a night does not accumulate them.</summary>
    private static void DropDeepSkyPlateMeshesFor(IReadOnlyList<RenderedDeepSkyObject> plates)
    {
        if (DeepSkyPlateMeshes.Count == plates.Count)
        {
            return;
        }

        RetainedPlateIds.Clear();
        for (var index = 0; index < plates.Count; index++)
        {
            RetainedPlateIds.Add(plates[index].Id);
        }

        StalePlateIds.Clear();
        foreach (var id in DeepSkyPlateMeshes.Keys)
        {
            if (!RetainedPlateIds.Contains(id))
            {
                StalePlateIds.Add(id);
            }
        }

        for (var index = 0; index < StalePlateIds.Count; index++)
        {
            DeepSkyPlateMeshes[StalePlateIds[index]].Dispose();
            DeepSkyPlateMeshes.Remove(StalePlateIds[index]);
        }
    }

    private static void RenderDeepSkyQuad(
        ICoreClientAPI clientApi,
        IStandardShaderProgram shader,
        RenderedDeepSkyObject deepSkyObject,
        int textureId,
        Matrix4 residualRotation,
        float fovMultiplier,
        double naturalDarkness,
        float[] modelMatrixBuffer)
    {
        if (!DeepSkyPlateMeshes.TryGetValue(deepSkyObject.Id, out var plateMesh))
        {
            return;
        }

        var alpha = DeepSkyPlateVisibility.CalculateOpacity(deepSkyObject.Brightness, fovMultiplier, naturalDarkness) * fogOpacity;
        if (alpha <= 0.001f)
        {
            return;
        }

        var modelMatrix = BuildSkyModelMatrix(clientApi, residualRotation);
        var tint = Set(
            ScratchTint,
            Math.Clamp(deepSkyObject.TintR, 0.0f, 1.0f),
            Math.Clamp(deepSkyObject.TintG, 0.0f, 1.0f),
            Math.Clamp(deepSkyObject.TintB, 0.0f, 1.0f),
            alpha);

        ((IShaderProgram)shader).Uniform("skyShaded", 0);
        shader.RgbaTint = tint;
        shader.RgbaLightIn = Set(ScratchLight, tint.R, tint.G, tint.B, 1f);
        shader.Tex2D = textureId;
        CopyToFloatArray(modelMatrix, modelMatrixBuffer);
        ((IShaderProgram)shader).UniformMatrix("modelMatrix", modelMatrixBuffer);
        DrawMesh(clientApi, plateMesh);
        ((IShaderProgram)shader).Uniform("skyShaded", 0);
    }

    private static int ResolveDeepSkyTexture(ICoreClientAPI clientApi, RenderedDeepSkyObject deepSkyObject)
    {
        foreach (var texturePath in deepSkyObject.TexturePaths)
        {
            if (TryGetDeepSkyTexture(clientApi, texturePath, out var textureId))
            {
                return textureId;
            }
        }

        // A plate with no photograph behind it is simply not drawn, which is right but silent: from
        // the eyepiece it is indistinguishable from an object that has not risen. Said once per
        // object, since the draw loop asks again every frame.
        if (PlatesReportedWithoutTexture.Add(deepSkyObject.Id))
        {
            clientApi.Logger.Warning(
                "AstraTerra is not drawing deep-sky object {0} ({1}): none of its textures could be loaded ({2}).",
                deepSkyObject.Id,
                deepSkyObject.DisplayName,
                string.Join(", ", deepSkyObject.TexturePaths));
        }

        return 0;
    }

    private static bool TryGetDeepSkyTexture(ICoreClientAPI clientApi, string texturePath, out int textureId)
    {
        textureId = 0;
        if (DeepSkyTextures.TryGetValue(texturePath, out var loaded))
        {
            textureId = loaded.TextureId;
            return true;
        }

        if (FailedDeepSkyTexturePaths.Contains(texturePath))
        {
            return false;
        }

        try
        {
            // Clamped, so smoothing at a plate's border does not pull in its opposite edge.
            var texture = SkyTextureLoader.TryLoad(clientApi, texturePath, SkyTextureWrap.ClampToEdge);
            if (texture is not null)
            {
                DeepSkyTextures[texturePath] = texture;
                textureId = texture.TextureId;
                clientApi.Logger.Notification("AstraTerra deep-sky texture resolved: configured={0}; loaded={1}; textureId={2}", texturePath, SkyTextureLoader.ToAssetPath(texturePath), textureId);
                return true;
            }
        }
        catch (Exception exception)
        {
            clientApi.Logger.Error("AstraTerra could not load deep-sky texture {0}: {1}", texturePath, exception);
        }

        FailedDeepSkyTexturePaths.Add(texturePath);
        return false;
    }

    private static FieldInfo? FindField(params string[] names)
    {
        foreach (var name in names)
        {
            var field = typeof(SystemRenderSunMoon).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (field is not null)
            {
                return field;
            }
        }

        return null;
    }

    private static IReadOnlyList<RenderedPlanet> FilterDrawablePlanets(IReadOnlyList<RenderedPlanet> visiblePlanets)
    {
        var drawablePlanets = DrawablePlanets;
        drawablePlanets.Clear();
        foreach (var planet in visiblePlanets)
        {
            if (planet.Brightness >= MinimumStarAlpha)
            {
                drawablePlanets.Add(planet);
            }
        }

        return drawablePlanets;
    }

    /// <summary>
    /// Refreshes the projected star buffers when the sky has turned or the observer has moved far
    /// enough to matter, and reports whether it did.
    /// </summary>
    private static bool EnsureProjectedStars(
        IReadOnlyList<StarCatalogEntry> stars,
        double latitudeDeg,
        double localSiderealDeg,
        double brightnessBias)
    {
        if (ProjectedStars.Count > 0 &&
            Math.Abs(latitudeDeg - cachedStarLatitudeDeg) < StarRefreshThresholdDeg &&
            Math.Abs(CelestialMath.ShortestAngularDistanceDegrees(cachedStarSiderealDeg, localSiderealDeg)) < StarRefreshThresholdDeg &&
            Math.Abs(brightnessBias - cachedStarBrightnessBias) < 0.005)
        {
            return false;
        }

        StarRenderModel.ProjectVisibleStars(stars, latitudeDeg, localSiderealDeg, brightnessBias, ProjectedStars);
        DrawableStars.Clear();
        foreach (var star in ProjectedStars)
        {
            if (star.Brightness >= MinimumStarAlpha)
            {
                DrawableStars.Add(star);
            }
        }

        cachedStarLatitudeDeg = latitudeDeg;
        cachedStarSiderealDeg = localSiderealDeg;
        cachedStarBrightnessBias = brightnessBias;
        starMeshesDirty = true;
        return true;
    }

    /// <summary>
    /// Reprojects the scope's deep-sky plates when the sky has turned far enough to be worth it, and
    /// reports nothing: what changed is the list, and the meshes built from it.
    /// </summary>
    /// <remarks>
    /// This runs on the star projection's threshold, but keeps its own cached angle. The star path
    /// can be switched off, or have no star above the horizon, on a night where the scope still has
    /// plates to draw, and a plate held to a projection the stars had abandoned would sit still
    /// while the sky turned underneath it.
    /// </remarks>
    private static void EnsureProjectedDeepSkyObjects(
        IReadOnlyList<DeepSkyObjectEntry> objects,
        double latitudeDeg,
        double localSiderealDeg,
        double brightnessBias)
    {
        if (objects.Count == 0)
        {
            if (ProjectedDeepSkyObjects.Count > 0)
            {
                ProjectedDeepSkyObjects.Clear();
                deepSkyPlateMeshesDirty = true;
            }

            cachedDeepSkyLatitudeDeg = double.NaN;
            cachedDeepSkySiderealDeg = double.NaN;
            cachedDeepSkyBrightnessBias = double.NaN;
            return;
        }

        // The cached angle rather than the list's length: a sky whose plates have all set is a
        // projection that found nothing, not a projection that has not been made, and asking again
        // sixty times a second would answer nothing every time.
        if (double.IsFinite(cachedDeepSkySiderealDeg) &&
            Math.Abs(latitudeDeg - cachedDeepSkyLatitudeDeg) < StarRefreshThresholdDeg &&
            Math.Abs(CelestialMath.ShortestAngularDistanceDegrees(cachedDeepSkySiderealDeg, localSiderealDeg)) < StarRefreshThresholdDeg &&
            Math.Abs(brightnessBias - cachedDeepSkyBrightnessBias) < 0.005)
        {
            return;
        }

        DeepSkyRenderModel.ProjectVisibleObjects(objects, latitudeDeg, localSiderealDeg, brightnessBias, ProjectedDeepSkyObjects);
        cachedDeepSkyLatitudeDeg = latitudeDeg;
        cachedDeepSkySiderealDeg = localSiderealDeg;
        cachedDeepSkyBrightnessBias = brightnessBias;
        deepSkyPlateMeshesDirty = true;
    }

    /// <summary>Drops the projected sky when no path needs it, so a switched-off star path costs nothing.</summary>
    private static bool ClearProjectedStars()
    {
        if (ProjectedStars.Count == 0 && DrawableStars.Count == 0)
        {
            return false;
        }

        ProjectedStars.Clear();
        DrawableStars.Clear();
        starMeshesDirty = true;
        cachedStarLatitudeDeg = double.NaN;
        cachedStarSiderealDeg = double.NaN;
        cachedStarBrightnessBias = double.NaN;
        return true;
    }

    /// <summary>
    /// The figure on the disc in hand, deserialized only when the disc's own text has changed.
    /// </summary>
    /// <remarks>
    /// Same bargain as <see cref="ReadJournalCached"/> and for the same reason: this runs on the
    /// render thread every frame, and a disc that has not been engraved since the last one must not
    /// be parsed again. A blank disc reads as nothing to draw rather than as an empty figure, so the
    /// sky pass can skip the whole of this when there is no figure to show.
    /// </remarks>
    private static SkyDiscFigure? ReadDiscFigureCached(ItemStack? stack)
    {
        var json = stack?.Attributes?.GetString(SkyDiscFigureStore.FigureJsonAttribute, null);
        if (string.IsNullOrWhiteSpace(json))
        {
            cachedDiscFigureJson = null;
            cachedDiscFigure = null;
            return null;
        }

        if (!string.Equals(json, cachedDiscFigureJson, StringComparison.Ordinal))
        {
            cachedDiscFigureJson = json;
            var read = SkyDiscFigureStore.Read(stack);
            cachedDiscFigure = read is { IsBlank: false } ? read : null;
        }

        return cachedDiscFigure;
    }

    private static ConstellationJournal? ReadJournalCached(ItemStack? stack)
    {
        var json = stack?.Attributes?.GetString(ConstellationBookService.JournalJsonAttribute, null);
        if (string.IsNullOrWhiteSpace(json))
        {
            cachedJournalJson = null;
            cachedJournal = null;
            return null;
        }

        if (!string.Equals(json, cachedJournalJson, StringComparison.Ordinal))
        {
            cachedJournalJson = json;
            cachedJournal = ConstellationBookService.ReadJournal(stack);
        }

        return cachedJournal;
    }

    private static MeteorShowerReading? FindStrongestReading(IReadOnlyList<MeteorShowerReading> readings)
    {
        for (var index = 0; index < readings.Count; index++)
        {
            if (readings[index].ObservedHourlyRate > 0.0)
            {
                return readings[index];
            }
        }

        return null;
    }

    private static void EnsureStarTextures(ICoreClientAPI clientApi)
    {
        EnsureStarTexture(clientApi, StarTexturePath, ref starTextureId, ref starTextureLoadFailed);
        EnsureStarTexture(clientApi, FaintStarTexturePath, ref faintStarTextureId, ref faintStarTextureLoadFailed);
        EnsureStarTexture(clientApi, TelescopeStarTexturePath, ref telescopeStarTextureId, ref telescopeStarTextureLoadFailed);
        EnsureStarTexture(clientApi, TelescopeFaintStarTexturePath, ref telescopeFaintStarTextureId, ref telescopeFaintStarTextureLoadFailed);
        EnsureStarTexture(clientApi, TelescopePlanetTexturePath, ref telescopePlanetTextureId, ref telescopePlanetTextureLoadFailed);
    }

    private static void EnsureSkyMarkTexture(ICoreClientAPI clientApi)
    {
        EnsureStarTexture(clientApi, SkyMarkTexturePath, ref skyMarkTextureId, ref skyMarkTextureLoadFailed);
    }

    /// <summary>
    /// Loads the glow map smoothed and mipmapped, which is what the scope needs from it.
    /// </summary>
    /// <remarks>
    /// Repeating rather than clamped: the map wraps at galactic longitude 180, and repeat is what lets
    /// the smoothing carry across that seam. It also wraps the two poles into each other, which is
    /// harmless because both are near-black sky.
    /// </remarks>
    private static void EnsureMilkyWayTexture(ICoreClientAPI clientApi)
    {
        if (milkyWayTexture is not null || milkyWayTextureLoadFailed)
        {
            return;
        }

        try
        {
            milkyWayTexture = SkyTextureLoader.TryLoad(clientApi, MilkyWayTexturePath, SkyTextureWrap.Repeat);
            if (milkyWayTexture is null)
            {
                milkyWayTextureLoadFailed = true;
                clientApi.Logger.Warning("AstraTerra could not find the Milky Way texture {0}.", SkyTextureLoader.ToAssetPath(MilkyWayTexturePath));
                return;
            }

            clientApi.Logger.Notification("AstraTerra Milky Way texture resolved: loaded={0}; textureId={1}", SkyTextureLoader.ToAssetPath(MilkyWayTexturePath), milkyWayTexture.TextureId);
        }
        catch (Exception exception)
        {
            milkyWayTextureLoadFailed = true;
            clientApi.Logger.Error("AstraTerra could not load the Milky Way texture {0}: {1}", MilkyWayTexturePath, exception);
        }
    }

    private static void EnsureStarTexture(ICoreClientAPI clientApi, string texturePath, ref int textureId, ref bool loadFailed)
    {
        if (textureId != 0 || loadFailed)
        {
            return;
        }

        try
        {
            foreach (var candidate in ExpandTextureCandidates(texturePath))
            {
                textureId = clientApi.Render.GetOrLoadTexture(new AssetLocation(candidate));
                if (textureId != 0)
                {
                    clientApi.Logger.Notification("AstraTerra star texture resolved: configured={0}; loaded={1}; textureId={2}", texturePath, candidate, textureId);
                    return;
                }
            }
        }
        catch (Exception exception)
        {
            loadFailed = true;
            clientApi.Logger.Error("AstraTerra could not load star texture {0}: {1}", texturePath, exception);
        }
    }

    private static IEnumerable<string> ExpandTextureCandidates(string path)
    {
        var loadPath = ResolveTextureLoadPath(path);
        yield return loadPath;
        if (!string.Equals(loadPath, path, StringComparison.OrdinalIgnoreCase))
        {
            yield return path;
        }

        if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            var withoutExtension = path[..^4];
            if (!string.Equals(withoutExtension, loadPath, StringComparison.OrdinalIgnoreCase))
            {
                yield return withoutExtension;
            }
        }
    }

    private static string ResolveTextureLoadPath(string path)
    {
        var domainSeparatorIndex = path.IndexOf(':', StringComparison.Ordinal);
        if (domainSeparatorIndex < 0)
        {
            return path;
        }

        var domain = path[..domainSeparatorIndex];
        var rest = path[(domainSeparatorIndex + 1)..];
        if (!rest.StartsWith("textures/", StringComparison.OrdinalIgnoreCase))
        {
            rest = "textures/" + rest;
        }

        if (!rest.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            rest += ".png";
        }

        return domain + ":" + rest;
    }

    private static (float Red, float Green, float Blue) ColorFromTemperature(double temperatureKelvin)
    {
        var kelvin = Math.Clamp(temperatureKelvin, 2500.0, 12000.0) / 100.0;
        double red;
        double green;
        double blue;

        if (kelvin <= 66.0)
        {
            red = 255.0;
            green = 99.4708025861 * Math.Log(kelvin) - 161.1195681661;
            blue = kelvin <= 19.0 ? 0.0 : 138.5177312231 * Math.Log(kelvin - 10.0) - 305.0447927307;
        }
        else
        {
            red = 329.698727446 * Math.Pow(kelvin - 60.0, -0.1332047592);
            green = 288.1221695283 * Math.Pow(kelvin - 60.0, -0.0755148492);
            blue = 255.0;
        }

        return (
            (float)Math.Clamp(red / 255.0, 0.55, 1.0),
            (float)Math.Clamp(green / 255.0, 0.55, 1.0),
            (float)Math.Clamp(blue / 255.0, 0.55, 1.0));
    }

    /// <summary>
    /// Writes a colour into an existing <see cref="Vec4f"/> and hands it back, so the draw loop can
    /// keep one instance instead of allocating a class per body per frame.
    /// </summary>
    private static Vec4f Set(Vec4f target, float red, float green, float blue, float alpha)
    {
        target.R = red;
        target.G = green;
        target.B = blue;
        target.A = alpha;
        return target;
    }

    // Every GL call the sky pass issues goes through these three, so the diagnostic line counts the
    // work the GPU was actually asked to do rather than the length of a list that happened to match.
    private static void DrawMesh(ICoreClientAPI clientApi, MeshRef mesh)
    {
        Metrics.CountDrawCall();
        clientApi.Render.RenderMesh(mesh);
    }

    private static MeshRef UploadMesh(ICoreClientAPI clientApi, MeshData meshData)
    {
        Metrics.CountMeshUpload();
        return clientApi.Render.UploadMesh(meshData);
    }

    private static void UpdateMesh(ICoreClientAPI clientApi, MeshRef mesh, MeshData meshData)
    {
        Metrics.CountMeshUpdate();
        clientApi.Render.UpdateMesh(mesh, meshData);
    }

    private static void CopyToFloatArray(Matrix4 matrix, float[] target)
    {
        target[0] = matrix.M11;
        target[1] = matrix.M12;
        target[2] = matrix.M13;
        target[3] = matrix.M14;
        target[4] = matrix.M21;
        target[5] = matrix.M22;
        target[6] = matrix.M23;
        target[7] = matrix.M24;
        target[8] = matrix.M31;
        target[9] = matrix.M32;
        target[10] = matrix.M33;
        target[11] = matrix.M34;
        target[12] = matrix.M41;
        target[13] = matrix.M42;
        target[14] = matrix.M43;
        target[15] = matrix.M44;
    }

    private static double ToDegrees(double radians)
    {
        return radians * 180.0 / Math.PI;
    }

    private static void LogSkyStep(float deltaTime, string message, params object[] args)
    {
        if (api is null)
        {
            return;
        }

        secondsSinceLastSkipLog += deltaTime;
        if (secondsSinceLastSkipLog < 5)
        {
            return;
        }

        secondsSinceLastSkipLog = 0;

        // Debug log, not the client's main log: this fires for as long as the sky pass is skipped,
        // which is every frame of every day, and players were reporting client-main.log full of it.
        api.Logger.VerboseDebug("AstraTerra sky step: " + message, args);
    }
}
