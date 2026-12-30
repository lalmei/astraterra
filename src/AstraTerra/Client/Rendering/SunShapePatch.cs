using AstraTerra.Config;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.Client.NoObf;

namespace AstraTerra.Client.Rendering;

/// <summary>
/// Hands Vintage Story's sun renderer the picture the player asked for: its own square, or a disc of
/// the same size.
/// </summary>
/// <remarks>
/// The texture is a field on the renderer, loaded once from the game's texture cache, so this sets
/// it before each frame and the game draws the sun exactly as before, from the other picture. Its
/// place, size, glow and light are untouched. The texture in use is kept for anything that has to
/// follow the drawn sun's shape, such as a near body hiding it.
/// </remarks>
[HarmonyPatch(typeof(SystemRenderSunMoon), nameof(SystemRenderSunMoon.OnRenderFrame3D))]
public static class SunShapePatch
{
    private static readonly AccessTools.FieldRef<SystemRenderSunMoon, int>? SunTexture =
        AccessTools.Field(typeof(SystemRenderSunMoon), "suntextureId") is null
            ? null
            : AccessTools.FieldRefAccess<SystemRenderSunMoon, int>("suntextureId");

    private static int squareTexture;
    private static int roundTexture;

    /// <summary>The client this draws for, or null when no world is open.</summary>
    public static ICoreClientAPI? Api { get; set; }

    /// <summary>The shape to draw, read every frame.</summary>
    public static Func<SunShape>? Shape { get; set; }

    /// <summary>The texture the sun was last drawn with, 0 before the first frame.</summary>
    public static int CurrentTexture { get; private set; }

    [HarmonyPrefix]
    public static void Prefix(SystemRenderSunMoon __instance)
    {
        if (SunTexture is null || Api is not { } api)
        {
            return;
        }

        var wanted = Shape?.Invoke() == SunShape.Round
            ? Load(api, ref roundTexture, new AssetLocation("astraterra", "environment/sun-round.png"))
            : Load(api, ref squareTexture, new AssetLocation("environment/sun.png"));
        if (wanted > 0)
        {
            SunTexture(__instance) = wanted;
        }

        CurrentTexture = SunTexture(__instance);
    }

    public static void Reset()
    {
        Api = null;
        Shape = null;
        CurrentTexture = 0;
        squareTexture = 0;
        roundTexture = 0;
    }

    // The game's texture cache: the square is the very texture the game loaded for itself.
    private static int Load(ICoreClientAPI api, ref int texture, AssetLocation location)
    {
        if (texture <= 0)
        {
            texture = api.Render.GetOrLoadTexture(location);
        }

        return texture;
    }
}
