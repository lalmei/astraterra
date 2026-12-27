namespace AstraTerra.Observation;

/// <summary>Where the sextant's round field sits on a screen of this size.</summary>
public readonly record struct SextantEyepiece(int Width, int Height)
{
    /// <summary>Side of the square the brass frame is painted on.</summary>
    public float Size => Math.Min(Width, Height) * .86f;

    public float Radius => Size * .5f * .90f;

    /// <summary>Width of the soft edge between the field and the frame.</summary>
    public float Feather => Math.Max(2f, Radius * .01f);
}
