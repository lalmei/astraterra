using AstraTerra.Astronomy;
using AstraTerra.Config;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace AstraTerra.Client.Rendering;

/// <summary>
/// Draws the moon from the pictures the player asked for, in place of the game's own disc — or
/// stands down and leaves that disc alone.
/// </summary>
/// <remarks>
/// <para>
/// Only the picture changes. Where the moon is, what phase it is in, how much light it sheds and how
/// that phase advances are all still Vintage Story's — this reads them and draws what they describe,
/// so a mod or a command that moves the moon moves this too. Pixel art and photographs are eight
/// faces of a surface worth pointing a telescope at; vanilla is the original disc, for anyone who
/// would rather have it back.
/// </para>
/// <para>
/// A pass of its own rather than part of the star pass, because the moon is up in daylight and the
/// star pass is not. It draws before opaque terrain, so a moon that has set is occluded by the
/// ground.
/// </para>
/// </remarks>
public sealed class MoonDiscRenderer : IRenderer
{
    /// <summary>Just after the sun and moon, and before the near bodies that may hide it.</summary>
    public const double MoonDiscRenderOrder = 0.305;

    /// <summary>Just inside the star sphere: the moon is between the observer and the stars.</summary>
    private const float SkyDistance = 39.6f;

    /// <summary>
    /// How far the moon may move before its geometry is rebuilt. Well under what the eye can catch at
    /// the naked eye, and under what a telescope can either: magnification multiplies any step.
    /// </summary>
    private const double PositionToleranceRadians = 0.0002;

    private readonly ICoreClientAPI api;
    private readonly AstraTerraConfig config;
    private readonly float[] modelMatrix = IdentityModelMatrix();
    private static readonly Vec4f NoFog = new(0f, 0f, 0f, 1f);
    private readonly Dictionary<string, int> textureIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> failedTexturePaths = new(StringComparer.Ordinal);
    private MeshRef? mesh;
    private MeshRef? sunOccluder;
    private bool coversSun;
    private SkyDirection lastDirection;
    private SkyDirection lastSun;
    private double lastPhaseExact = double.NaN;
    private bool renderingDisabledAfterFailure;

    public MoonDiscRenderer(ICoreClientAPI api, AstraTerraConfig config)
    {
        this.api = api;
        this.config = config;
    }

    public double RenderOrder => MoonDiscRenderOrder;

    public int RenderRange => 9999;

    /// <summary>
    /// Whether Vintage Story's own moon should stand down, which it should exactly while this one is
    /// being drawn in its place. Read by the patch that suppresses it, which cannot see this instance.
    /// </summary>
    public static bool HidesVanillaMoon { get; private set; }

    public void OnRenderFrame(float deltaTime, EnumRenderStage stage)
    {
        if (renderingDisabledAfterFailure || stage != EnumRenderStage.Opaque)
        {
            return;
        }

        try
        {
            HidesVanillaMoon = Draw();
        }
        catch (Exception exception)
        {
            renderingDisabledAfterFailure = true;
            HidesVanillaMoon = false;
            api.Logger.Error("AstraTerra stopped drawing the moon after a render failure: {0}", exception);
        }
    }

    public void Dispose()
    {
        mesh?.Dispose();
        mesh = null;
        sunOccluder?.Dispose();
        sunOccluder = null;
        HidesVanillaMoon = false;
    }

    /// <summary>Draws the moon, and reports whether the game's own should therefore stay hidden.</summary>
    private bool Draw()
    {
        // A world that is itself a moon has no moon of its own, and the near-body pass has already
        // taken Vintage Story's off the sky. Drawing one here would put it back.
        if (NearBodyRenderer.HidesVanillaMoon)
        {
            return false;
        }

        if (!StarfieldModeParser.ShowsAstraTerra(config.GetStarfieldMode()))
        {
            return false;
        }

        var moonArt = config.GetMoonArtStyle();
        if (!MoonArtStyleParser.ReplacesVanillaMoon(moonArt))
        {
            return false;
        }

        var entity = api.World.Player?.Entity;
        if (entity is null)
        {
            return false;
        }

        var calendar = api.World.Calendar;

        // This pass owns the disc, so the moon may be read at the observer's own time rather than
        // the world's, which is what keeps it in step with the longitude-aware sun and star field.
        var moonTotalDays = LocalMoonTime.MoonTotalDays(
            calendar.TotalDays,
            ObserverLongitude.ForObserver(entity.Pos.X, api.World),
            astraTerraDrawsTheMoon: true);
        var moonPosition = calendar.GetMoonPosition(entity.Pos.XYZ, moonTotalDays).Clone().Normalize();
        var direction = new SkyDirection(moonPosition.X, moonPosition.Y, moonPosition.Z);
        var face = MoonDiscModel.FullFace;
        var textureId = ResolveTexture(
            face,
            SolarSystemTextures.Resolve(face.TexturePath, MoonArtStyleParser.ToTextureStyle(moonArt)));
        if (textureId == 0)
        {
            // With no picture there is nothing to put in the game's moon's place, so it keeps the sky.
            return false;
        }

        // Below the horizon it is still this pass's moon -- the game's must stay hidden, or it would
        // reappear at moonset -- there is simply nothing to draw.
        var altitudeSine = direction.Y + Math.Sin(MoonDiscModel.AngularDiameterDeg * 0.5 * Math.PI / 180.0);
        if (altitudeSine < Math.Sin(MoonDiscModel.HorizonCutoffDeg * Math.PI / 180.0))
        {
            return true;
        }

        // The visible sun is already the observer's, so both bodies are now in the same local frame
        // and the bright limb points at the sun this moon is actually lit by.
        var sunPosition = calendar.GetSunPosition(entity.Pos.XYZ, calendar.TotalDays).Clone().Normalize();
        var sun = new SkyDirection(sunPosition.X, sunPosition.Y, sunPosition.Z);
        EnsureMesh(direction, sun, VanillaMoonPhase.ExactAt(calendar, moonTotalDays));
        if (mesh is null)
        {
            return false;
        }

        // The sky sphere is centred on the player's eye, the same origin every other sky pass draws in.
        modelMatrix[13] = (float)entity.LocalEyePos.Y
            - ((float)entity.Pos.Y - api.World.SeaLevel) / 10000f;

        var render = api.Render;
        var shader = render.StandardShader;
        var daylight = (float)SkyDaylight.Read(api);

        // The air in front of the moon: dimmer and redder low down, veiled by the weather and more
        // by day near the horizon. The sun's cut-out is left alone: it hides sunlight, not the moon.
        var altitudeDeg = Math.Asin(Math.Clamp(direction.Y, -1.0, 1.0)) * 180.0 / Math.PI;
        var look = SkyAtmospherePolicy.ServerEnabled
            ? SkyAtmosphere.LookAt(altitudeDeg, SkyAirReader.Read(api))
            : AtmosphereLook.None;

        render.GlDisableCullFace();
        render.GLDisableDepthTest();
        render.GLDepthMask(false);
        try
        {
            shader.Use();
            shader.Uniform("skyShaded", 0);
            shader.RgbaAmbientIn = ColorUtil.WhiteRgbVec;
            shader.RgbaFogIn = NoFog;
            shader.ExtraGlow = 0;
            shader.FogMinIn = 0f;
            shader.FogDensityIn = 0f;
            shader.DontWarpVertices = 0;
            shader.AddRenderFlags = 0;
            shader.ExtraZOffset = 0f;
            shader.NormalShaded = 0;
            shader.OverlayOpacity = 0f;
            shader.ExtraGodray = 0f;
            shader.AlphaTest = 0.01f;
            shader.ViewMatrix = render.CameraMatrixOriginf;
            shader.ProjectionMatrix = render.CurrentProjectionMatrix;
            shader.RgbaLightIn = ColorUtil.WhiteArgbVec;
            shader.Tex2D = textureId;
            ((IShaderProgram)shader).UniformMatrix("modelMatrix", modelMatrix);

            // The night side of the picture is solid black, which is what the moon is: after dark it
            // is a bite out of the star field, and the disc is drawn as the opaque thing it is. By day
            // that same black would be a hole in a blue sky, so the picture is added to the sky
            // instead, where black contributes nothing and only the lit crescent shows -- which is
            // also how a daytime moon looks. Between the two the pass crossfades.
            if (daylight < 1f)
            {
                render.GlToggleBlend(true, EnumBlendMode.Standard);
                shader.RgbaTint = new Vec4f(look.Red, look.Green, look.Blue, (1f - daylight) * look.Opacity);
                render.RenderMesh(mesh);
            }

            // Added light cannot hide anything, so by day the sun would shine straight through a new
            // moon and there could be no eclipse. Where the moon stands in front of the sun, the
            // sunlight behind it is taken back first; the lit surface is then added as usual.
            if (daylight > 0f && coversSun && sunOccluder is not null)
            {
                render.GlToggleBlend(true, EnumBlendMode.Standard);
                shader.RgbaTint = new Vec4f(1f, 1f, 1f, daylight);
                render.RenderMesh(sunOccluder);
            }

            if (daylight > 0f)
            {
                render.GlToggleBlend(true, EnumBlendMode.Glow);
                shader.RgbaTint = new Vec4f(
                    look.Red * look.Opacity,
                    look.Green * look.Opacity,
                    look.Blue * look.Opacity,
                    daylight);
                render.RenderMesh(mesh);
            }
        }
        finally
        {
            shader.Stop();
            render.GLDepthMask(true);
            render.GlToggleBlend(false, EnumBlendMode.Standard);
            render.GlEnableCullFace();
            render.GLEnableDepthTest();
        }

        return true;
    }

    /// <summary>
    /// Rebuilds the moon when it has actually moved or its continuous illumination has changed.
    /// </summary>
    private void EnsureMesh(SkyDirection direction, SkyDirection sun, double phaseExact)
    {
        if (mesh is not null
            && PhaseSeparation(phaseExact, lastPhaseExact) < 0.01
            && Separation(direction, lastDirection) < PositionToleranceRadians
            && Separation(sun, lastSun) < PositionToleranceRadians)
        {
            return;
        }

        mesh = Upload(mesh, MoonDiscMeshBuilder.Build(direction, sun, phaseExact, SkyDistance));

        coversSun = MoonDiscMeshBuilder.CanCoverSun(direction, sun);
        if (coversSun)
        {
            sunOccluder = Upload(sunOccluder, MoonDiscMeshBuilder.BuildSunOccluder(direction, sun, SkyDistance));
        }

        lastDirection = direction;
        lastSun = sun;
        lastPhaseExact = phaseExact;
    }

    private MeshRef Upload(MeshRef? existing, MeshData meshData)
    {
        if (existing is null)
        {
            return api.Render.UploadMesh(meshData);
        }

        api.Render.UpdateMesh(existing, meshData);
        return existing;
    }

    /// <param name="texturePath">
    /// The picture the face resolves to under the art the player has chosen, which is what is
    /// loaded and cached: the same face draws from a different file when the choice changes.
    /// </param>
    private int ResolveTexture(MoonPhaseFace face, string texturePath)
    {
        if (textureIds.TryGetValue(texturePath, out var textureId))
        {
            return textureId;
        }

        if (failedTexturePaths.Contains(texturePath))
        {
            return 0;
        }

        try
        {
            textureId = api.Render.GetOrLoadTexture(new AssetLocation(texturePath + ".png"));
            if (textureId != 0)
            {
                textureIds[texturePath] = textureId;
                return textureId;
            }
        }
        catch (Exception exception)
        {
            api.Logger.Error("AstraTerra could not load the moon texture {0}: {1}", texturePath, exception);
        }

        // Said once per face: with no picture the game's own moon keeps the sky, which is a working
        // sky rather than an empty one.
        failedTexturePaths.Add(texturePath);
        api.Logger.Warning(
            "AstraTerra is leaving Vintage Story's moon in place: the {0} texture could not be loaded ({1}).",
            face.DisplayName,
            texturePath);
        return 0;
    }

    private static double Separation(SkyDirection left, SkyDirection right)
    {
        var dot = (left.X * right.X) + (left.Y * right.Y) + (left.Z * right.Z);
        return Math.Acos(Math.Clamp(dot, -1.0, 1.0));
    }

    private static double PhaseSeparation(double left, double right)
    {
        if (!double.IsFinite(left) || !double.IsFinite(right))
        {
            return double.PositiveInfinity;
        }

        var distance = Math.Abs((left - right) % 8.0);
        return Math.Min(distance, 8.0 - distance);
    }

    private static float[] IdentityModelMatrix()
        =>
        [
            1f, 0f, 0f, 0f,
            0f, 1f, 0f, 0f,
            0f, 0f, 1f, 0f,
            0f, 0f, 0f, 1f
        ];
}
