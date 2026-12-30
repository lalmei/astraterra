using System.Numerics;
using AstraTerra.Astronomy;
using Vintagestory.API.Client;

namespace AstraTerra.Client.Rendering;

/// <summary>
/// Shared geometry and per-catalog textures. Each frame updates only the observer,
/// spin phase and the small set of bodies that can affect this draw.
/// </summary>
internal sealed class NearBodySpherePass(ICoreClientAPI api, NearBodyCatalog catalog) : IDisposable
{
    private const string Name = "astranearbody";

    /// <summary>
    /// One seed for every near body: the same air is in front of a moon and the giant behind it,
    /// so they shiver together.
    /// </summary>
    private const int SeeingSeed = 0x4e454152;
    private readonly Dictionary<string, LoadedTexture> textures = new(StringComparer.Ordinal);
    private readonly float[] shadowData = new float[NearBodyContacts.MaximumBodies * 4];
    private MeshRef? quad;
    private MeshRef? annulus;
    private LoadedTexture? bands;
    private int sunTexture;
    private IShaderProgram? shader;
    private bool reported;

    public static bool Supports(NearBodyCatalog catalog)
    {
        if (catalog.Bodies.Count > NearBodyContacts.MaximumBodies) return false;
        var hasParent = false;
        foreach (var entry in catalog.Bodies)
        {
            if (entry.Kind == NearBodyKind.ParentPlanet)
            {
                if (hasParent || entry.Face.SurfaceMap is null) return false;
                hasParent = true;
                if (entry.Face.Ring is { RadialRgba: null }) return false;
            }
            else if (entry.Orbit is null || entry.Face.Ring is not null) return false;
        }
        return hasParent;
    }

    private IShaderProgram Program()
    {
        if (shader is { Disposed: false }) return shader;
        // The game owns registered programs and disposes them on shader reload.
        var program = api.Shader.NewShaderProgram();
        program.AssetDomain = "astraterra";
        api.Shader.RegisterFileShaderProgram(Name, program);
        if (program.LoadError || !program.Compile())
            throw new InvalidOperationException("Failed to load " + Name);
        return shader = program;
    }

    private LoadedTexture Upload(int width, int height, int[] pixels)
    {
        var texture = new LoadedTexture(api) { Width = width, Height = height };
        api.Render.LoadOrUpdateTextureFromRgba(pixels, true, 0, ref texture);
        if (texture.TextureId != 0) return texture;
        texture.Dispose();
        throw new InvalidOperationException("Failed to upload a near-body texture.");
    }

    private void Prepare()
    {
        foreach (var entry in catalog.Bodies)
        {
            var face = entry.Face;
            var map = face.SurfaceMap;
            textures.Add(entry.Id, Upload(map?.Width ?? face.Size, map?.Height ?? face.Size,
                map?.RgbaPixels ?? face.RgbaPixels));
            if (face.Ring is { RadialRgba: { } row } ring)
            {
                bands = Upload(row.Length, 1, row);
                annulus = api.Render.UploadMesh(RingMesh(ring));
            }
        }
        quad = api.Render.UploadMesh(GlobeMesh());
        // The game's cached sun texture, the one it draws the sun with; 0 if it is missing.
        sunTexture = api.Render.GetOrLoadTexture(new Vintagestory.API.Common.AssetLocation("environment/sun.png"));
    }

    public void Draw(List<PlacedNearBody> visible, List<NearBodyShadows> system,
        double days, float daylight, float[] model, Vector2 scopeScale, SkyAir air, double seconds)
    {
        var program = Program();
        if (quad is null) Prepare();
        var render = api.Render;
        var sun = NearBodyShadows.Vector(visible[0].SunDirection);
        program.Use();
        try
        {
            program.UniformMatrix("modelMatrix", model);
            program.UniformMatrix("viewMatrix", render.CameraMatrixOriginf);
            program.UniformMatrix("projectionMatrix", render.CurrentProjectionMatrix);
            program.Uniform("scopeScale", scopeScale.X, scopeScale.Y);
            program.Uniform("sunDir", sun.X, sun.Y, sun.Z);
            program.BindTexture2D("ringTex", bands?.TextureId ?? textures[visible[0].Body.Id].TextureId, 1);
            program.Uniform("ring", 0f, 0f, 0f, 0f);
            // Whatever the game drew the sun with this frame, so a round sun is hidden as a disc.
            var drawnSun = SunShapePatch.CurrentTexture > 0 ? SunShapePatch.CurrentTexture : sunTexture;
            program.Uniform("sunShape", drawnSun > 0 ? 1 : 0);
            if (drawnSun > 0) program.BindTexture2D("sunTex", drawnSun, 2);
            SetSky(program);
            NearBodyShadows parent = default;
            foreach (var owner in system)
            {
                if (owner.Body.Kind != NearBodyKind.ParentPlanet) continue;
                parent = owner;
                SetWeather(program, owner.Body.Face.Weather, days);
                if (bands is not null && owner.Ring is { } ring)
                {
                    program.Uniform("ring", (float)ring.Inner, (float)ring.Outer, (float)ring.Division, (float)ring.Opacity);
                    program.Uniform("ringBody", owner.Center.X, owner.Center.Y, owner.Center.Z, owner.Radius);
                    program.Uniform("ringPole", owner.Normal.X, owner.Normal.Y, owner.Normal.Z);
                }
            }

            if (parent.Body is null) throw new InvalidOperationException("Missing planet for the spherical sky.");
            PlacedNearBody? ringed = null;
            foreach (var placed in visible)
            {
                if (placed.Body.Face.Ring is not null) ringed = placed;
                SetAtmosphere(program, placed, air, seconds);
                DrawBody(program, placed, sun, days, daylight, system, parent, false);
            }
            if (ringed is not null && annulus is not null)
            {
                SetAtmosphere(program, ringed, air, seconds);
                DrawBody(program, ringed, sun, days, daylight, system, parent, true);
            }
            if (!reported)
            {
                api.Logger.Event("AstraTerra spherical sky active: bodies={0}, maps={1}, ring={2}, weather={3}, planetshine=True, shared globe quad.",
                    system.Count, catalog.Bodies.Count(b => b.Face.SurfaceMap is not null), bands is not null, parent.Body.Face.Weather is not null);
                reported = true;
            }
        }
        finally
        {
            program.Stop();
        }
    }

    // The game keeps the sky's daylight out of the public API; without it the
    // bite falls back to the body's dark night side.
    private static readonly HarmonyLib.AccessTools.FieldRef<DefaultShaderUniforms, float>? SkyDaylight =
        HarmonyLib.AccessTools.DeclaredField(typeof(DefaultShaderUniforms), "SkyDaylight") is null
            ? null
            : HarmonyLib.AccessTools.FieldRefAccess<DefaultShaderUniforms, float>("SkyDaylight");

    /// <summary>The values the game paints its sky with, so a bite in the sun takes the sky's colour.</summary>
    private void SetSky(IShaderProgram program)
    {
        var uniforms = api.Render.ShaderUniforms;
        var known = SkyDaylight is not null && uniforms.SkyTextureId > 0 && uniforms.GlowTextureId > 0;
        program.Uniform("skyKnown", known ? 1 : 0);
        if (!known) return;
        var ambient = api.Ambient;
        var fog = ambient.BlendedFogColor;
        program.BindTexture2D("skyTex", uniforms.SkyTextureId, 3);
        program.BindTexture2D("glowTex", uniforms.GlowTextureId, 4);
        program.Uniform("skyLook", SkyDaylight!(uniforms), uniforms.SunsetMod, uniforms.PlayerToSealevelOffset,
            ambient.BlendedFogMin + Math.Max(ambient.BlendedFogDensity * 120f - 0.12f, 0f));
        program.Uniform("skyFog", fog.R, fog.G, fog.B, fog.A);
        program.Uniform("flatFog", uniforms.FlagFogDensity, uniforms.FlatFogStartYPos);
    }

    /// <summary>The air in front of this body: the weather, and the seeing at its altitude.</summary>
    private static void SetAtmosphere(IShaderProgram program, PlacedNearBody placed, SkyAir air, double seconds)
    {
        if (!SkyAtmospherePolicy.ServerEnabled)
        {
            // The fourth component off: the shader draws the body as it was tuned, without the air.
            program.Uniform("atmosphere", 1f, 0f, 0f, 0f);
            return;
        }

        var (across, up) = SkyAtmosphere.SeeingOffsetDeg(seconds, SeeingSeed, placed.AltitudeDeg);
        const double radians = Math.PI / 180.0;
        program.Uniform("atmosphere", SkyAtmosphere.WeatherOpacity(air), (float)(across * radians),
            (float)(up * radians), 1f);
    }

    private static void SetWeather(IShaderProgram program, NearBodyWeather? weather, double days)
    {
        if (weather is null)
        {
            program.Uniform("air", 1f, 1f, 1f, 0f);
            program.Uniform("jets", 0f, 0f, 0f, 0f);
            return;
        }

        var (jets, vortex) = weather.At(days);
        program.Uniform("air", weather.Red, weather.Green, weather.Blue, weather.Rim);
        program.Uniform("jets", jets.X, jets.Y, jets.Z, jets.W);
        program.Uniform("vortex", vortex.X, vortex.Y, vortex.Z, vortex.W);
        program.Uniform("stormTint", weather.StormRed, weather.StormGreen, weather.StormBlue);
    }

    private void DrawBody(IShaderProgram program, PlacedNearBody placed, Vector3 sun, double days,
        float daylight, List<NearBodyShadows> system, in NearBodyShadows parent, bool onRing)
    {
        var body = new NearBodyShadows(placed);
        var face = placed.Body.Face;
        var map = face.SurfaceMap;
        var bounce = MoonPlanetshine.At(parent, body, sun);
        program.Uniform("bounce", bounce.X, bounce.Y, bounce.Z, bounce.W);
        program.Uniform("body", body.Center.X, body.Center.Y, body.Center.Z, body.Radius);
        program.Uniform("rightAxis", body.Right.X, body.Right.Y, body.Right.Z);
        program.Uniform("upAxis", body.Up.X, body.Up.Y, body.Up.Z);
        program.Uniform("pole", body.Normal.X, body.Normal.Y, body.Normal.Z);
        program.Uniform("material", (float)placed.Body.Brightness, (float)placed.HorizonFade, daylight,
            (float)(map?.PhaseAt(days) ?? 0));
        program.Uniform("discFraction", (float)face.DiscFraction);
        program.Uniform("mapped", map is null ? 0 : 1);
        program.Uniform("ringPass", onRing ? 1 : 0);
        program.BindTexture2D("surfaceTex", textures[placed.Body.Id].TextureId, 0);
        var count = NearBodyContacts.Collect(body, sun, system, onRing, daylight > 0, shadowData);
        program.Uniform("count", count);
        if (count > 0) program.Uniforms4("casters", count, shadowData);
        api.Render.RenderMesh(onRing ? annulus! : quad!);
    }

    private static MeshData Mesh(int vertices, int indices) =>
        new(vertices, indices, withNormals: false, withUv: true, withRgba: true, withFlags: true)
        { mode = EnumDrawMode.Triangles };

    private static MeshData GlobeMesh()
    {
        var m = Mesh(4, 6);
        const float pad = 1.06f;
        Vertex(m, -pad, -pad, 0); Vertex(m, pad, -pad, 0);
        Vertex(m, -pad, pad, 0); Vertex(m, pad, pad, 0);
        Strip(m, 0);
        return m;
    }

    private static MeshData RingMesh(NearBodyRing ring)
    {
        // A narrow annulus bounds fragment work even when viewed edge-on.
        // The shader intersects the actual plane, including the inner edge.
        const int sectors = 192;
        var m = Mesh(2 * (sectors + 1), 6 * sectors);
        for (var i = 0; i <= sectors; i++)
        {
            var (s, c) = MathF.SinCos(i % sectors * MathF.Tau / sectors);
            var inner = (float)ring.Inner;
            var outer = (float)ring.Outer * 1.001f;
            Vertex(m, c * inner, s * inner, 0);
            Vertex(m, c * outer, s * outer, 0);
            if (i > 0) Strip(m, (i - 1) * 2);
        }
        return m;
    }

    private static void Vertex(MeshData mesh, float x, float y, float z) =>
        mesh.AddVertexWithFlags(x, y, z, 0, 0, -1, 0);

    private static void Strip(MeshData mesh, int i)
    {
        mesh.AddIndex(i); mesh.AddIndex(i+1); mesh.AddIndex(i+2);
        mesh.AddIndex(i+1); mesh.AddIndex(i+3); mesh.AddIndex(i+2);
    }

    public void Dispose()
    {
        quad?.Dispose();
        annulus?.Dispose();
        bands?.Dispose();
        foreach (var texture in textures.Values) texture.Dispose();
        textures.Clear();
        shader?.Dispose();
    }
}
