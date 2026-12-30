using AstraTerra.Astronomy;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.Client.NoObf;

namespace AstraTerra.Client.Rendering;

/// <summary>
/// Draws the bodies near enough to show a disc: the planet a moon world hangs beneath, and the
/// sibling moons crossing that sky.
/// </summary>
/// <remarks>
/// <para>
/// A pass of its own rather than part of the star pass, because these bodies are not stars in any
/// respect that matters here. They are up in daylight, they are wide enough to need geometry rather
/// than a sprite, and they must be drawn over the star field rather than among it. It runs just
/// after the sun and moon and before terrain, so the ground still covers whatever has set.
/// </para>
/// <para>
/// Nothing is drawn until something authors a catalog -- a world with an ordinary sky has no near
/// bodies, and this pass then costs one comparison per frame.
/// </para>
/// </remarks>
public sealed class NearBodyRenderer : IRenderer
{
    /// <summary>After the sun, moon and star field, before opaque terrain occludes what has set.</summary>
    public const double NearBodyRenderOrder = 0.31;

    /// <summary>Just inside the star sphere: these bodies are between the observer and the stars.</summary>
    private const float SkyDistance = 39.5f;

    /// <summary>How far a body may drift before its mesh is rebuilt: a fifth of an arcminute.</summary>
    private const double PositionTolerance = 0.00006;

    /// <summary>How far the sun may move before the shading is redone: a tenth of a degree.</summary>
    private const double SunTolerance = 0.0017;

    /// <summary>
    /// How far a body in front may move before the hole it cuts in this one is redone: three
    /// arcminutes.
    /// </summary>
    /// <remarks>
    /// Held far looser than the body's own position, and for the same reason the sun is: an
    /// occluder only decides where a face stops being drawn, not where anything is placed. The body
    /// a player actually watches move is rebuilt on its own tolerance regardless, and the one
    /// carrying tens of thousands of vertices is usually the parent planet, which does not move at
    /// all -- so a sibling slipping behind it is the small mesh moving, not the large one.
    /// </remarks>
    private const double OccluderTolerance = 0.0009;

    /// <summary>
    /// How much a body may swell or shrink before its mesh is rebuilt. A sibling's distance changes
    /// over a synodic period, so its disc breathes; held to the same fraction of a degree its
    /// position is.
    /// </summary>
    private const double SizeTolerance = 0.003;

    private readonly ICoreClientAPI api;
    private readonly Dictionary<string, BodyPass> passes = new(StringComparer.Ordinal);
    private readonly float[] modelMatrix = IdentityModelMatrix();
    private readonly List<PlacedNearBody> inFront = [];
    private readonly List<NearBodyShadows> casters = [];
    private readonly List<PlacedNearBody> placed = [];

    // Refilled each frame and handed straight over: the star pass reads it where it lies rather
    // than taking a copy, and both passes run on the render thread.
    private readonly List<SkyOccultingDisc> occulters = [];
    private static readonly Vec4f NoFog = new(0f, 0f, 0f, 1f);
    private NearBodyCatalog catalog = NearBodyCatalog.Empty;
    private NearBodyCatalog? pending;
    private NearBodySpherePass? spheres;
    private bool renderingDisabledAfterFailure;

    public NearBodyRenderer(ICoreClientAPI api)
    {
        this.api = api;
    }

    internal TelescopeScopeRenderer? Telescope { get; set; }

    public double RenderOrder => NearBodyRenderOrder;

    public int RenderRange => 9999;

    /// <summary>
    /// Whether the game's own moon should stand down. Read by the patch that suppresses it, which
    /// cannot see this instance.
    /// </summary>
    public static bool HidesVanillaMoon { get; private set; }

    /// <summary>Hands over the bodies to draw. Takes effect on the next frame.</summary>
    public void Apply(NearBodyCatalog? replacement)
    {
        pending = replacement ?? NearBodyCatalog.Empty;
        renderingDisabledAfterFailure = false;
    }

    public void OnRenderFrame(float deltaTime, EnumRenderStage stage)
    {
        if (renderingDisabledAfterFailure || stage != EnumRenderStage.Opaque)
        {
            return;
        }

        if (pending is { } replacement)
        {
            pending = null;
            catalog = replacement;
            spheres?.Dispose();
            spheres = NearBodySpherePass.Supports(catalog) ? new NearBodySpherePass(api, catalog) : null;
            HidesVanillaMoon = replacement.HidesVanillaMoon;
            RetireUnusedPasses(replacement);
        }

        if (catalog.Bodies.Count == 0)
        {
            SkyDiscsInFront.Clear();
            return;
        }

        try
        {
            Draw();
        }
        catch (Exception exception)
        {
            renderingDisabledAfterFailure = true;
            HidesVanillaMoon = false;
            SkyDiscsInFront.Clear();
            api.Logger.Error("AstraTerra stopped drawing near bodies after a render failure: {0}", exception);
        }
    }

    public void Dispose()
    {
        foreach (var pass in passes.Values)
        {
            pass.Dispose();
        }

        spheres?.Dispose();
        spheres = null;
        passes.Clear();
        HidesVanillaMoon = false;
        SkyDiscsInFront.Clear();
    }

    private void Draw()
    {
        var calendar = api.World.Calendar;
        var entity = api.World.Player?.Entity;
        if (entity is null)
        {
            SkyDiscsInFront.Clear();
            return;
        }

        var position = entity.Pos;
        var latitude = LatitudeMapper.MapGameLatitude(
            position.Z,
            calendar.OnGetLatitude is null ? null : z => calendar.OnGetLatitude(z));
        var longitude = ObserverLongitude.ForObserver(position.X, api.World);
        var localSiderealAngle = CelestialMath.GetVanillaAlignedLocalSiderealAngle(
            calendar.TotalDays,
            Math.Max(1, calendar.DaysPerYear),
            Math.Max(1.0, calendar.HoursPerDay),
            longitude);

        var sunPosition = calendar.GetSunPosition(position.XYZ, calendar.TotalDays).Clone().Normalize();
        // The longitude goes in twice on purpose: once inside the sidereal angle, which turns the
        // star field for this observer, and once on its own, which carries the bodies fixed to the
        // ground round with it. Handing over only the first cancels it and pins them to the screen.
        var bodies = NearBodyRenderModel.Place(
            catalog,
            calendar.TotalDays,
            latitude,
            localSiderealAngle,
            new SkyDirection(sunPosition.X, sunPosition.Y, sunPosition.Z),
            longitude, includeHidden: true);
        placed.Clear();
        casters.Clear();
        foreach (var body in bodies)
        {
            // Home moons use independent tracks with no common distance scale. Parent and
            // sibling orbits share a scale, including shadow casters below our horizon.
            if (body.Body.Kind == NearBodyKind.ParentPlanet || body.Body.Orbit is not null)
            {
                casters.Add(new NearBodyShadows(body));
            }
            if (body.HorizonFade > 0) placed.Add(body);
        }
        if (placed.Count == 0)
        {
            SkyDiscsInFront.Clear();
            return;
        }

        // What these globes hide is the star pass's business, and that pass has already run this
        // frame: it reads what was placed here last frame. Published before anything is drawn, so a
        // body that fails to draw is not left standing in the star field's way.
        PublishOcculters(placed);

        // The sky sphere is centred on the player's eye, the same origin the star pass draws in.
        modelMatrix[13] = (float)entity.LocalEyePos.Y
            - ((float)entity.Pos.Y - api.World.SeaLevel) / 10000f;

        var render = api.Render;
        var shader = render.StandardShader;
        var standardActive = false;

        render.GlToggleBlend(true, EnumBlendMode.Standard);
        render.GlDisableCullFace();
        render.GLDisableDepthTest();
        render.GLDepthMask(false);
        try
        {
            if (spheres is not null)
            {
                try
                {
                    spheres.Draw(placed, casters, calendar.TotalDays, (float)SkyDaylight.Read(api),
                        modelMatrix, Telescope?.SkyScale() ?? default, SkyAirReader.Read(api),
                        api.ElapsedMilliseconds / 1000.0);
                    return;
                }
                catch (Exception error)
                {
                    api.Logger.Warning("AstraTerra spherical sky unavailable, using mesh rendering: {0}", error);
                    spheres.Dispose();
                    spheres = null;
                }
            }
            shader.Use();
            standardActive = true;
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
            shader.RgbaTint = new Vec4f(1f, 1f, 1f, 1f);
            shader.RgbaLightIn = ColorUtil.WhiteArgbVec;
            ((IShaderProgram)shader).UniformMatrix("modelMatrix", modelMatrix);

            var daylight = SkyDaylight.Read(api);

            // Farthest first, and every body is told what is still to come in front of it, so it
            // can be cut away where a nearer globe blocks it rather than drawn under one and left
            // to show through. The order is the occultation either way -- depth is off in this
            // pass -- but only the cut actually removes what is hidden.
            for (var index = 0; index < placed.Count; index++)
            {
                // Refilled rather than sliced: this runs every frame, and neither the mesh builder
                // nor the pass keeps hold of it past the call.
                inFront.Clear();
                for (var nearer = index + 1; nearer < placed.Count; nearer++)
                {
                    inFront.Add(placed[nearer]);
                }

                PassFor(placed[index].Body).Draw(shader, placed[index], SkyDistance, daylight, inFront, casters);
            }

            // A ring spans many depths. Its front arc may even be nearer than a transiting moon.
            // Blend after all globes, with individual ring vertices depth-tested against the moons.
            foreach (var body in placed)
            {
                if (body.Body.Face.Ring is not null) PassFor(body.Body).DrawRing(shader);
            }
        }
        finally
        {
            if (standardActive) shader.Stop();
            render.GLDepthMask(true);
            render.GlToggleBlend(false, EnumBlendMode.Standard);
            render.GlEnableCullFace();
            render.GLEnableDepthTest();
        }
    }

    /// <summary>
    /// Leaves the star pass the globes it must not draw stars through.
    /// </summary>
    /// <remarks>
    /// The globe only, and taken down with the haze the same way the cut between two near bodies is:
    /// a body the horizon has is not drawn, and one that is not drawn cannot be hiding anything.
    /// How solidly the body draws against a daylit sky is not asked, because that is the question
    /// that caused this: a disc at a quarter opacity still blocks every star behind it.
    /// </remarks>
    private void PublishOcculters(IReadOnlyList<PlacedNearBody> placed)
    {
        occulters.Clear();
        for (var index = 0; index < placed.Count; index++)
        {
            var body = placed[index];
            occulters.Add(new SkyOccultingDisc(
                body.Direction,
                body.GlobeAngularDiameterDeg,
                body.HorizonFade));
        }

        SkyDiscsInFront.PublishNearBodies(occulters);
    }

    private BodyPass PassFor(NearBodyEntry body)
    {
        if (passes.TryGetValue(body.Id, out var pass) && pass.Matches(body))
        {
            return pass;
        }

        pass?.Dispose();
        pass = new BodyPass(api, body);
        passes[body.Id] = pass;
        return pass;
    }

    private void RetireUnusedPasses(NearBodyCatalog replacement)
    {
        var live = replacement.Bodies.Select(static body => body.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var id in passes.Keys.Where(id => !live.Contains(id)).ToList())
        {
            passes[id].Dispose();
            passes.Remove(id);
        }
    }

    private static float[] IdentityModelMatrix()
        =>
        [
            1f, 0f, 0f, 0f,
            0f, 1f, 0f, 0f,
            0f, 0f, 1f, 0f,
            0f, 0f, 0f, 1f
        ];

    /// <summary>One body's texture and mesh, kept for as long as that body is in the catalog.</summary>
    private sealed class BodyPass
    {
        private readonly ICoreClientAPI api;
        private readonly NearBodyFace face;
        private LoadedTexture texture;
        private MeshRef? mesh;
        private MeshData? meshData;
        private MeshRef? ringMesh;
        private LoadedTexture? ringTexture;
        private NearBodyShadows[] lastCasters = [];
        private bool uploaded;
        private SkyDirection lastDirection;
        private SkyDirection lastSun;
        private double lastDaylight = -1.0;
        private double lastAngularDiameter = -1.0;
        private (SkyDirection Direction, double AngularDiameterDeg, double HorizonFade)[] lastOccluders = [];

        public BodyPass(ICoreClientAPI api, NearBodyEntry body)
        {
            this.api = api;
            face = body.Face;
            texture = new LoadedTexture(api) { Width = face.Size, Height = face.Size };
        }

        public bool Matches(NearBodyEntry body) => ReferenceEquals(body.Face, face);

        public void Draw(
            IStandardShaderProgram shader,
            PlacedNearBody placed,
            float radius,
            double daylight,
            IReadOnlyList<PlacedNearBody> occluders,
            IReadOnlyList<NearBodyShadows> shadows)
        {
            EnsureTexture();
            if (texture.TextureId == 0)
            {
                return;
            }

            // A face is tens of thousands of vertices, and nothing about it changes quickly: the sky
            // turns, the sun moves, and both do it slowly enough that rebuilding on every frame is
            // work nobody sees. Rebuild when the geometry has actually moved.
            if (mesh is null || HasMoved(placed, daylight, occluders) || ShadowsMoved(shadows))
            {
                // The upload copies the vertices out, so the next rebuild can refill the same arrays.
                meshData = NearBodyMeshBuilder.Build([placed], radius, capacity: 1, daylight, occluders, shadows, meshData);
                if (mesh is null)
                {
                    mesh = api.Render.UploadMesh(meshData);
                }
                else
                {
                    api.Render.UpdateMesh(mesh, meshData);
                }

                if (ringTexture is { TextureId: not 0 })
                {
                    var data = NearBodyMeshBuilder.BuildRing(placed, radius, shadows);
                    if (ringMesh is null) ringMesh = api.Render.UploadMesh(data);
                    else api.Render.UpdateMesh(ringMesh, data);
                }
                lastCasters = shadows.ToArray();
                lastDirection = placed.Direction;
                lastSun = placed.SunDirection;
                lastDaylight = daylight;
                lastAngularDiameter = placed.AngularDiameterDeg;
                lastOccluders = occluders
                    .Select(static body => (body.Direction, body.AngularDiameterDeg, body.HorizonFade))
                    .ToArray();
            }

            shader.Tex2D = texture.TextureId;
            api.Render.RenderMesh(mesh);
        }

        public void DrawRing(IStandardShaderProgram shader)
        {
            if (ringMesh is not null && ringTexture is not null)
            {
                shader.Tex2D = ringTexture.TextureId;
                api.Render.RenderMesh(ringMesh);
            }
        }

        private bool ShadowsMoved(IReadOnlyList<NearBodyShadows> shadows)
        {
            if (shadows.Count != lastCasters.Length) return true;
            for (var i = 0; i < shadows.Count; i++)
            {
                var delta = lastCasters[i].Center - shadows[i].Center;
                if (!ReferenceEquals(lastCasters[i].Body, shadows[i].Body)
                    || delta.LengthSquared() > OccluderTolerance * OccluderTolerance) return true;
            }
            return false;
        }

        public void Dispose()
        {
            mesh?.Dispose();
            mesh = null;
            meshData = null;
            texture.Dispose();
            ringMesh?.Dispose();
            ringTexture?.Dispose();
        }

        /// <summary>
        /// Whether anything has changed enough to be worth rebuilding tens of thousands of
        /// vertices for.
        /// </summary>
        /// <remarks>
        /// Where the body is and where its light comes from are held to very different standards.
        /// A body's own position is the thing a player watches move, and it is baked into the
        /// vertices, so the tolerance on it has to be far below what the eye can catch -- through a
        /// telescope especially, where magnification multiplies any step. A tenth of a degree was
        /// enough to make a moon crossing the sky visibly stutter. The sun only shades those
        /// vertices, and a tenth of a degree of it changes nothing anyone can see.
        ///
        /// The saving is kept where it was worth having: a tidally locked world's parent planet
        /// does not move at all, and it is the body with the vertices.
        /// </remarks>
        private bool HasMoved(PlacedNearBody placed, double daylight, IReadOnlyList<PlacedNearBody> occluders)
            => Math.Abs(daylight - lastDaylight) > 0.01
               || Math.Abs(placed.AngularDiameterDeg - lastAngularDiameter) > SizeTolerance
               || Separation(placed.Direction, lastDirection) > PositionTolerance
               || Separation(placed.SunDirection, lastSun) > SunTolerance
               || OccludersMoved(occluders);

        /// <summary>Whether the bodies in front of this one have changed enough to recut it.</summary>
        private bool OccludersMoved(IReadOnlyList<PlacedNearBody> occluders)
        {
            if (occluders.Count != lastOccluders.Length)
            {
                return true;
            }

            for (var index = 0; index < occluders.Count; index++)
            {
                var (direction, angularDiameter, fade) = lastOccluders[index];
                if (Separation(occluders[index].Direction, direction) > OccluderTolerance
                    || Math.Abs(occluders[index].AngularDiameterDeg - angularDiameter) > SizeTolerance
                    || Math.Abs(occluders[index].HorizonFade - fade) > 0.01)
                {
                    return true;
                }
            }

            return false;
        }

        private static double Separation(SkyDirection left, SkyDirection right)
        {
            var dot = (left.X * right.X) + (left.Y * right.Y) + (left.Z * right.Z);
            return Math.Acos(Math.Clamp(dot, -1.0, 1.0));
        }

        private void EnsureTexture()
        {
            if (uploaded)
            {
                return;
            }

            uploaded = true;
            texture.Width = face.Size;
            texture.Height = face.Size;
            api.Render.LoadOrUpdateTextureFromRgba(face.RgbaPixels, true, 0, ref texture);
            if (face.Ring?.Texture is { } band)
            {
                var row = face.Ring.RadialRgba;
                var loaded = new LoadedTexture(api) { Width = row?.Length ?? band.Size, Height = row is null ? band.Size : 1 };
                api.Render.LoadOrUpdateTextureFromRgba(row ?? band.RgbaPixels, true, 0, ref loaded);
                ringTexture = loaded;
            }
        }
    }
}

/// <summary>
/// Stands Vintage Story's moon down while near bodies replace it.
/// </summary>
/// <remarks>
/// The moon's scale is a field on the renderer rather than something the draw call takes, so this
/// zeroes it before the frame and puts it back the moment the catalog stops asking. Nothing else
/// about the moon changes: it still lights the world and still drives the phase the calendar
/// reports, so the day and the night keep the length and the brightness they had.
/// </remarks>
[HarmonyPatch(typeof(SystemRenderSunMoon), nameof(SystemRenderSunMoon.OnRenderFrame3D))]
public static class VanillaMoonSuppressionPatch
{
    private static float vanillaMoonScale;

    [HarmonyPrefix]
    [HarmonyPriority(Priority.First)]
    public static void Prefix(SystemRenderSunMoon __instance)
    {
        if (vanillaMoonScale <= 0f && __instance.moonScale > 0f)
        {
            vanillaMoonScale = __instance.moonScale;
        }

        // Either pass may have taken the moon: a moon world has none to show, and a world with one
        // draws it from AstraTerra unless the player asked for Vintage Story's disc back.
        var hidden = NearBodyRenderer.HidesVanillaMoon || MoonDiscRenderer.HidesVanillaMoon;
        __instance.moonScale = hidden ? 0f : vanillaMoonScale;
    }
}
