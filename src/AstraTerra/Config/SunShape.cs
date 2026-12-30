namespace AstraTerra.Config;

/// <summary>
/// How the sun is drawn: Vintage Story's own square, or a disc of the same size.
/// </summary>
/// <remarks>
/// Only the picture changes. The sun's place, size, light and the length of an eclipse are the
/// same either way; the disc only matches the round bodies around it.
/// </remarks>
public enum SunShape
{
    Square,
    Round
}

public static class SunShapeParser
{
    public const string SquareValue = "square";
    public const string RoundValue = "round";

    /// <summary>What an absent or unreadable setting falls back to: the game's own square.</summary>
    public const SunShape DefaultShape = SunShape.Square;

    public static bool TryParse(string? value, out SunShape shape)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case SquareValue:
            case "vanilla":
                shape = SunShape.Square;
                return true;
            case RoundValue:
            case "disc":
            case "disk":
            case "circle":
                shape = SunShape.Round;
                return true;
            default:
                shape = DefaultShape;
                return false;
        }
    }

    public static SunShape ParseOrDefault(string? value)
        => TryParse(value, out var shape) ? shape : DefaultShape;

    public static string ToConfigValue(SunShape shape)
        => shape == SunShape.Round ? RoundValue : SquareValue;
}
