namespace AstraTerra.Observation;

/// <summary>The tinted glasses that swing between the sextant's two mirrors.</summary>
public enum SextantShade
{
    Clear,
    Red,
    Green,
    Smoke
}

public static class SextantShades
{
    public static SextantShade Next(SextantShade shade)
        => shade == SextantShade.Smoke ? SextantShade.Clear : shade + 1;

    /// <summary>How much red, green and blue the glass lets through.</summary>
    public static (float Red, float Green, float Blue) Transmission(SextantShade shade) => shade switch
    {
        SextantShade.Red => (0.62f, 0.20f, 0.12f),
        SextantShade.Green => (0.22f, 0.42f, 0.16f),
        SextantShade.Smoke => (0.14f, 0.13f, 0.12f),
        _ => (1f, 1f, 1f)
    };
}
