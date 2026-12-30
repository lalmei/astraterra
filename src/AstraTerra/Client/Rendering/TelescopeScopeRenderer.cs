using AstraTerra.Client.Observation;
using AstraTerra.Observation;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using AstraTerra.Infrastructure;

namespace AstraTerra.Client.Rendering;

public sealed class TelescopeScopeRenderer : IRenderer
{
    private const string BrassScopeTexturePath = "textures/gui/telescope-scope.png";
    private const string PrecisionScopeTexturePath = "textures/gui/telescope-scope-precision.png";
    private const string DeepSkyScopeTexturePath = "textures/gui/telescope-scope-deepsky.png";
    private const int TransparentRgba = 0x00000000;
    private const float TitleTopMargin = 18.0f;

    private readonly ICoreClientAPI api;
    private readonly int[] scopeTextureIds = new int[3];
    private LoadedTexture maskTexture;
    private LoadedTexture? titleTexture;
    private TelescopeAperture uploadedMask;
    private string? titleText;

    public TelescopeScopeRenderer(ICoreClientAPI api)
    {
        this.api = api;
        maskTexture = new LoadedTexture(api)
        {
            Width = 1,
            Height = 1
        };
    }

    public double RenderOrder => 0.98;

    public int RenderRange => 9999;

    // The sky runs before the overlay. Keep the full sky on first use, on a
    // resize, and whenever the current scope or its mask is unavailable.
    internal System.Numerics.Vector2 SkyScale()
    {
        if (!TelescopeScopeState.IsScoped || api.HideGuis || maskTexture.TextureId == 0) return default;
        if (scopeTextureIds[(int)TelescopeScopeState.Optics.Tier] == 0) return default;
        var aperture = new TelescopeAperture(api.Render.FrameWidth, api.Render.FrameHeight);
        return aperture.SkyScale(uploadedMask, api.Settings.Int.Get("godRays", 1) != 0);
    }

    public void OnRenderFrame(float deltaTime, EnumRenderStage stage)
    {
        if (!TelescopeScopeState.IsScoped)
        {
            return;
        }

        var textureId = GetScopeTextureId(TelescopeScopeState.Optics.Tier);

        if (textureId == 0)
        {
            return;
        }

        var frameWidth = api.Render.FrameWidth;
        var frameHeight = api.Render.FrameHeight;
        var aperture = new TelescopeAperture(frameWidth, frameHeight);
        var size = aperture.Size;
        var x = (frameWidth - size) / 2f;
        var y = (frameHeight - size) / 2f;

        EnsureMaskTexture(aperture);
        if (maskTexture.TextureId != 0)
        {
            api.Render.Render2DTexture(maskTexture.TextureId, 0, 0, frameWidth, frameHeight, 998f, new Vec4f(1f, 1f, 1f, 1f));
        }

        api.Render.Render2DTexture(textureId, x, y, size, size, 999f, new Vec4f(1f, 1f, 1f, 1f));
        RenderTitle(frameWidth);
    }

    public void Dispose()
    {
        DeleteTexture(maskTexture);
        DeleteTexture(titleTexture);
    }

    private void EnsureMaskTexture(TelescopeAperture aperture)
    {
        if (maskTexture.TextureId != 0 && uploadedMask == aperture) return;

        var pixels = BuildScopeMask(aperture);
        maskTexture.Width = aperture.Width;
        maskTexture.Height = aperture.Height;
        api.Render.LoadOrUpdateTextureFromRgba(pixels, true, 0, ref maskTexture);
        uploadedMask = aperture;
    }

    private int GetScopeTextureId(TelescopeTier tier)
    {
        ref var textureId = ref scopeTextureIds[(int)tier];
        if (textureId == 0)
        {
            textureId = api.Render.GetOrLoadTexture(new AssetLocation("astraterra", TexturePath(tier)));
        }

        return textureId;
    }

    private static string TexturePath(TelescopeTier tier) => tier switch
    {
        TelescopeTier.DeepSky => DeepSkyScopeTexturePath,
        TelescopeTier.Precision => PrecisionScopeTexturePath,
        _ => BrassScopeTexturePath
    };

    /// <summary>The line over the eyepiece: the instrument, its magnification, and what it is doing.</summary>
    public static string TitleText(TelescopeOptics optics, int zoomStep, bool mounted, ObservationMode mode, bool? clockDrive = null)
    {
        var name = optics.Tier switch
        {
            TelescopeTier.DeepSky => AstraLang.Get("block-deepskytelescope"),
            TelescopeTier.Precision => AstraLang.Get("item-precisiontelescope"),
            _ => AstraLang.Get("item-brasstelescope")
        };
        var drive = clockDrive is { } on ? AstraLang.Get(on ? "scope-clock-on" : "scope-clock-off") + "    ·    " : "";
        var use = mounted
            ? drive + AstraLang.Get("scope-mounted-help")
            : TelescopeObservationState.ModeLabel(mode);
        return $"{name}    ·    {optics.MagnificationAt(zoomStep)}×    ·    {use}";
    }

    private void RenderTitle(int frameWidth)
    {
        var text = TitleText(
            TelescopeScopeState.Optics,
            TelescopeScopeState.ZoomStep,
            TelescopeScopeState.IsMounted,
            TelescopeScopeState.Mode,
            TelescopeScopeState.ClockDrive);
        if (titleTexture is null || titleText != text)
        {
            DeleteTexture(titleTexture);
            titleTexture = api.Gui.TextTexture.GenTextTexture(
                text,
                new CairoFont(18, GuiStyle.StandardFontName, ColorUtil.WhiteArgbDouble, ColorUtil.BlackArgbDouble),
                null);
            titleText = text;
        }

        if (titleTexture.TextureId == 0)
        {
            return;
        }

        var titleX = (frameWidth - titleTexture.Width) / 2f;
        api.Render.Render2DLoadedTexture(titleTexture, titleX, TitleTopMargin, 1000f);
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
                api.Logger.Warning("AstraTerra could not delete telescope texture during cleanup: {0}", exception.Message);
            }
        }

        texture.TextureId = 0;
    }

    private static int[] BuildScopeMask(TelescopeAperture aperture)
    {
        var (width, height) = aperture;
        var centerX = width * .5f;
        var centerY = height * .5f;
        var radius = aperture.Radius;
        var pixels = new int[width * height];
        var feather = aperture.Feather;
        var outerRadius = radius + feather;
        var innerRadius = radius - feather;
        var outerRadiusSquared = outerRadius * outerRadius;
        var innerRadiusSquared = innerRadius * innerRadius;

        for (var y = 0; y < height; y++)
        {
            var dy = y + 0.5f - centerY;
            for (var x = 0; x < width; x++)
            {
                var dx = x + 0.5f - centerX;
                var distanceSquared = (dx * dx) + (dy * dy);
                if (distanceSquared <= innerRadiusSquared)
                {
                    pixels[(y * width) + x] = TransparentRgba;
                    continue;
                }

                var alpha = 255;
                if (distanceSquared < outerRadiusSquared)
                {
                    var distance = MathF.Sqrt(distanceSquared);
                    alpha = (int)Math.Clamp(((distance - innerRadius) / (outerRadius - innerRadius)) * 255.0f, 0.0f, 255.0f);
                }

                pixels[(y * width) + x] = ColorUtil.ColorFromRgba(0, 0, 0, alpha);
            }
        }

        return pixels;
    }
}
