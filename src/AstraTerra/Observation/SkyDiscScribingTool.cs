using Vintagestory.API.Common;
using AstraTerra.Infrastructure;

namespace AstraTerra.Observation;

/// <summary>The simple edge a player must carry before putting a permanent mark on a sky disc.</summary>
public static class SkyDiscScribingTool
{
    public static string MissingMessage => AstraLang.Get("disc-needs-tool");

    /// <summary>Whether any hotbar slot carries loose flint or an item classified as a knife.</summary>
    public static bool HasInHotbar(IPlayer? player)
        => Hotbar.Any(player, IsScribingTool);

    /// <summary>Recognizes vanilla loose flint and vanilla or modded knives.</summary>
    public static bool IsScribingTool(ItemStack? stack)
    {
        var collectible = stack?.Collectible;
        if (collectible?.Tool == EnumTool.Knife)
        {
            return true;
        }

        return string.Equals(collectible?.Code?.Path, "flint", StringComparison.OrdinalIgnoreCase);
    }
}
