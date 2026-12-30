using AstraTerra.Astronomy;
using AstraTerra.Infrastructure;

namespace AstraTerra.Client.Rendering;

/// <summary>What the astrolabe says in words beside the dial: where the target is, and what it does next.</summary>
public static class AstrolabeReadingText
{
    public static string Position(AstrolabeReading reading)
    {
        if (reading.MotionState is AstrolabeMotionState.NeverRises)
        {
            return AstraLang.Get("reading-never-rises");
        }

        if (reading.MotionState is AstrolabeMotionState.BelowHorizon)
        {
            return AstraLang.Get("reading-below-horizon");
        }

        var motion = reading.MotionState switch
        {
            AstrolabeMotionState.Rising => AstraLang.Get("reading-rising"),
            AstrolabeMotionState.Culminating => AstraLang.Get("reading-near-highest"),
            _ => AstraLang.Get("reading-sinking")
        };
        return AstraLang.Get("reading-position", AstrolabeService.CompassPoint(reading.AzimuthDeg), reading.AltitudeDeg, motion);
    }

    /// <summary>The next events, soonest first, so the first thing said is the first thing to happen.</summary>
    public static string NextEvents(AstrolabeReading reading)
    {
        var highest = (Hours: reading.HoursUntilTransit, Text: AstraLang.Get("reading-highest", When(reading.HoursUntilTransit), reading.TransitAltitudeDeg));
        switch (reading.HorizonClass)
        {
            case AstrolabeHorizonClass.NeverRises:
                return string.Empty;
            case AstrolabeHorizonClass.Circumpolar:
                return Sentence($"{highest.Text} · " + AstraLang.Get("reading-never-sets"));
        }

        var events = new List<(double Hours, string Text)> { highest };
        if (reading.AltitudeDeg < 0 && reading.HoursUntilRise is { } rise)
        {
            events.Add((rise, AstraLang.Get("reading-rises", When(rise))));
        }
        else if (reading.AltitudeDeg >= 0 && reading.HoursUntilSet is { } set)
        {
            events.Add((set, AstraLang.Get("reading-sets", When(set))));
        }

        return Sentence(string.Join(" · ", events.OrderBy(entry => entry.Hours).Select(entry => entry.Text)));
    }

    private static string When(double hours) => hours < 0.05 ? AstraLang.Get("reading-now") : AstraLang.Get("reading-in-hours", hours);

    private static string Sentence(string text) => char.ToUpperInvariant(text[0]) + text[1..];
}
