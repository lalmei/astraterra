using AstraTerra.Astronomy;
using AstraTerra.Observation;
using OpenTK.Graphics.OpenGL;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.Client.NoObf;

namespace AstraTerra.Client.Rendering;

/// <summary>
/// The view through the sextant: the world straight ahead in the clear left half of the horizon
/// glass, and the world up the index mirror in the silvered right half.
/// </summary>
/// <remarks>
/// <c>SextantSightController</c> alternates the camera between the two sight lines. This keeps the
/// last finished picture of each, taken after the blit so that lighting, bloom and god rays are
/// already in it, and lays the two halves side by side.
/// </remarks>
public sealed class SextantViewRenderer : IRenderer
{
    private const string Hint = "Hold left and pull down: bring the body to the horizon    ·    Scroll: fine drum"
        + "    ·    Middle: grid    ·    Ctrl + middle: shade    ·    Sneak: write down";
    private const int ArcSegments = 64;
    private const int DirectView = 0;
    private const int MirrorView = 1;

    private static readonly Vec4f Black = new(0f, 0f, 0f, 1f);
    private static readonly Vec4f White = new(1f, 1f, 1f, 1f);
    private static readonly Vec4f HorizonColor = new(1f, 0.86f, 0.45f, 0.75f);

    private readonly ICoreClientAPI api;
    private readonly int[] views = new int[2];
    private readonly bool[] taken = new bool[2];
    private readonly MeshRef?[] halves = new MeshRef?[2];
    private int side;
    private LoadedTexture frameTexture;
    private LoadedTexture whiteTexture;
    private LoadedTexture? hintTexture;
    private SextantEyepiece frameAperture;
    private float verticalFocalTerm;

    public SextantViewRenderer(ICoreClientAPI api)
    {
        this.api = api;
        frameTexture = new LoadedTexture(api);
        whiteTexture = new LoadedTexture(api) { Width = 1, Height = 1 };
    }

    // Under the reading, which is at 0.99.
    public double RenderOrder => 0.985;

    public int RenderRange => 9999;

    /// <summary>
    /// How far below the middle of the screen the horizon is drawn when the camera looks at this
    /// altitude. Looking up puts it lower, so the two have the same sign.
    /// </summary>
    /// <param name="verticalFocalTerm">The projection matrix's <c>1 / tan(fovY / 2)</c>.</param>
    public static float HorizonOffsetPixels(double directAltitudeDeg, double verticalFocalTerm, double frameHeight)
        => (float)(Math.Tan(directAltitudeDeg * Math.PI / 180.0) * verticalFocalTerm * frameHeight * 0.5);

    /// <summary>
    /// Half of a disc filling the unit square from -1 to 1, y down, as the interface draws. The
    /// picture it samples has its first row at the bottom, as OpenGL reads a screen back.
    /// </summary>
    public static MeshData BuildHalfDisc(bool rightHalf)
    {
        var mesh = new MeshData(ArcSegments + 2, ArcSegments * 3, withNormals: false, withUv: true, withRgba: false, withFlags: false);
        mesh.AddVertex(0f, 0f, 0f, 0.5f, 0.5f);
        for (var i = 0; i <= ArcSegments; i++)
        {
            var angle = Math.PI * i / ArcSegments;
            var x = (float)Math.Sin(angle) * (rightHalf ? 1f : -1f);
            var y = (float)-Math.Cos(angle);
            mesh.AddVertex(x, y, 0f, (x + 1f) * 0.5f, (1f - y) * 0.5f);
        }

        for (var i = 1; i <= ArcSegments; i++)
        {
            mesh.AddIndex(0);
            mesh.AddIndex(i);
            mesh.AddIndex(i + 1);
        }

        return mesh;
    }

    public void OnRenderFrame(float deltaTime, EnumRenderStage stage)
    {
        if (!SextantReadingState.IsSighting)
        {
            taken[DirectView] = taken[MirrorView] = false;
            return;
        }

        if (stage == EnumRenderStage.Opaque)
        {
            verticalFocalTerm = api.Render.CurrentProjectionMatrix[5];
            return;
        }

        var aperture = new SextantEyepiece(api.Render.FrameWidth, api.Render.FrameHeight);
        if (aperture.Width < 16 || aperture.Height < 16)
        {
            return;
        }

        if (stage == EnumRenderStage.AfterBlit)
        {
            // A paused camera has not moved since the last picture, and may belong to either view.
            if (!api.IsGamePaused)
            {
                TakePicture(aperture);
            }
        }
        else if (stage == EnumRenderStage.Ortho)
        {
            Compose(aperture);
        }
    }

    public void Dispose()
    {
        for (var i = 0; i < 2; i++)
        {
            if (views[i] != 0)
            {
                GL.DeleteTexture(views[i]);
                views[i] = 0;
            }

            halves[i]?.Dispose();
            halves[i] = null;
        }

        frameTexture.Dispose();
        whiteTexture.Dispose();
        hintTexture?.Dispose();
    }

    private void TakePicture(SextantEyepiece aperture)
    {
        var wanted = (int)Math.Ceiling(aperture.Radius + aperture.Feather) * 2;
        GL.ActiveTexture(TextureUnit.Texture0);
        if (wanted != side)
        {
            side = wanted;
            taken[DirectView] = taken[MirrorView] = false;
            for (var i = 0; i < 2; i++)
            {
                AllocateView(ref views[i]);
            }
        }

        var x = (aperture.Width - side) / 2;
        var y = (aperture.Height - side) / 2;
        if (!SextantReadingState.IsMirrorFrame)
        {
            Copy(DirectView, x, y);
        }

        if (SextantReadingState.ShowsMirror)
        {
            Copy(MirrorView, x, y);
        }

        GL.BindTexture(TextureTarget.Texture2D, 0);
    }

    private void Copy(int view, int x, int y)
    {
        GL.BindTexture(TextureTarget.Texture2D, views[view]);
        GL.CopyTexSubImage2D(TextureTarget.Texture2D, 0, 0, 0, x, y, side, side);
        taken[view] = true;
    }

    // No alpha channel: the screen's own is not opaque everywhere, and would let the frame behind through.
    private void AllocateView(ref int texture)
    {
        if (texture == 0)
        {
            texture = GL.GenTexture();
        }

        GL.BindTexture(TextureTarget.Texture2D, texture);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgb8, side, side, 0, PixelFormat.Rgb, PixelType.UnsignedByte, IntPtr.Zero);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
    }

    private void Compose(SextantEyepiece aperture)
    {
        EnsureFrame(aperture);
        var render = api.Render;
        render.Render2DTexture(whiteTexture.TextureId, 0, 0, aperture.Width, aperture.Height, 996f, Black);

        // The first frame after the arm leaves zero has only one picture. It stands in for both.
        DrawHalf(DirectView, aperture, White);
        var (red, green, blue) = SextantShades.Transmission(SextantReadingState.Shade);
        DrawHalf(MirrorView, aperture, new Vec4f(red, green, blue, 1f));

        DrawHorizonLine(aperture);
        var size = aperture.Size;
        render.Render2DTexture(
            frameTexture.TextureId,
            (aperture.Width - size) / 2f,
            (aperture.Height - size) / 2f,
            size,
            size,
            999f,
            White);
        DrawHint(aperture);
    }

    private void DrawHalf(int half, SextantEyepiece aperture, Vec4f tint)
    {
        var view = taken[half] ? half : 1 - half;
        if (!taken[view])
        {
            return;
        }

        halves[half] ??= api.Render.UploadMesh(BuildHalfDisc(rightHalf: half == MirrorView));

        // The API's overload for a custom mesh takes no tint; the client's own does.
        ((ClientMain)api.World).Render2DTexture(
            halves[half],
            views[view],
            (aperture.Width - side) / 2f,
            (aperture.Height - side) / 2f,
            side,
            side,
            997f,
            tint);
    }

    /// <summary>
    /// Vintage Story's hills hide the true horizon almost everywhere, so the sextant carries its own,
    /// as a land surveyor's does. It is what a body is brought down to.
    /// </summary>
    private void DrawHorizonLine(SextantEyepiece aperture)
    {
        var offset = HorizonOffsetPixels(
            SkyBodyModel.GetCameraAltitudeDeg(api.World.Player.Entity.Pos.Pitch),
            verticalFocalTerm,
            aperture.Height);
        var radius = aperture.Radius;
        if (Math.Abs(offset) >= radius)
        {
            return;
        }

        var halfChord = MathF.Sqrt((radius * radius) - (offset * offset));
        var thickness = Math.Max(1f, aperture.Height / 720f);
        api.Render.Render2DTexture(
            whiteTexture.TextureId,
            (aperture.Width / 2f) - halfChord,
            (aperture.Height / 2f) + offset - (thickness / 2f),
            halfChord * 2f,
            thickness,
            998f,
            HorizonColor);
    }

    private void DrawHint(SextantEyepiece aperture)
    {
        hintTexture ??= api.Gui.TextTexture.GenTextTexture(
            Hint,
            new CairoFont(15, GuiStyle.StandardFontName, ColorUtil.WhiteArgbDouble, ColorUtil.BlackArgbDouble),
            null);
        api.Render.Render2DLoadedTexture(
            hintTexture,
            (aperture.Width - hintTexture.Width) / 2f,
            aperture.Height - hintTexture.Height - 14f,
            1000f);
    }

    private void EnsureFrame(SextantEyepiece aperture)
    {
        if (whiteTexture.TextureId == 0)
        {
            api.Render.LoadOrUpdateTextureFromRgba([unchecked((int)0xFFFFFFFF)], false, 0, ref whiteTexture);
        }

        if (frameTexture.TextureId != 0 && frameAperture == aperture)
        {
            return;
        }

        // The engine reallocates only when the pixel count disagrees with the texture's stated size,
        // so a resized frame has to start from a fresh texture rather than overrun the old one.
        frameTexture.Dispose();
        var size = (int)aperture.Size;
        frameTexture = new LoadedTexture(api);
        frameTexture.Width = size;
        frameTexture.Height = size;
        api.Render.LoadOrUpdateTextureFromRgba(PaintFrame(size, aperture.Radius), true, 0, ref frameTexture);
        frameAperture = aperture;
    }

    /// <summary>The brass eyepiece around the view, and the edge of the silvering down the middle of it.</summary>
    public static int[] PaintFrame(int size, float radius)
    {
        var pixels = new int[size * size];
        var center = size * 0.5f;
        var rim = center - radius;
        var seam = Math.Max(1f, size / 700f);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var dx = x + 0.5f - center;
                var dy = y + 0.5f - center;
                var distance = MathF.Sqrt((dx * dx) + (dy * dy));
                if (distance < radius - 1f)
                {
                    pixels[(y * size) + x] = Math.Abs(dx) <= seam ? ColorUtil.ColorFromRgba(24, 20, 16, 170) : 0;
                    continue;
                }

                // Across the rim: a dark inner lip, a rounded brass band, then nothing.
                var across = (distance - radius) / rim;
                var coverage = Math.Clamp(distance - radius + 1f, 0f, 1f) * Math.Clamp(center - distance, 0f, 1f);
                var bevel = across < 0.18f ? 0.12f : 0.35f + (0.65f * MathF.Sin(MathF.PI * Math.Clamp((across - 0.18f) / 0.82f, 0f, 1f)));
                var light = bevel * (0.78f - (0.22f * (dx + dy) / (distance * 1.4142f)));
                pixels[(y * size) + x] = ColorUtil.ColorFromRgba(
                    (int)(196 * light),
                    (int)(152 * light),
                    (int)(70 * light),
                    (int)(255 * coverage));
            }
        }

        return pixels;
    }
}
