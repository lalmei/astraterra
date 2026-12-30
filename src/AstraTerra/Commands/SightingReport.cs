using AstraTerra.Observation;
using AstraTerra.Infrastructure;

namespace AstraTerra.Commands;

/// <summary>
/// The ledger as a listing, for <c>.stars sightings</c> and <c>.stars classify</c>.
/// </summary>
/// <remarks>
/// A book page is a fine record and a poor worktable: an observer deciding what they have been
/// looking at wants the sets side by side with their rates, and wants to point at one of them. Until
/// the chart lives on an instrument, this is where that work happens.
/// </remarks>
public static class SightingReport
{
    public static string Describe(ObservationLog log)
    {
        ArgumentNullException.ThrowIfNull(log);

        if (log.Observations.Count == 0)
        {
            return AstraLang.Get("sightings-none");
        }

        var lines = new List<string> { AstraLang.Get("sightings-count", log.Observations.Count) };
        foreach (var record in log.Observations.OrderBy(record => record.Id))
        {
            var claim = log.FindClaimFor(record.Id);
            var conclusion = claim is null ? string.Empty : $"  [{claim.DisplayName}]";
            lines.Add($"#{record.Id} {record.Describe()}{conclusion}");
        }

        lines.Add(string.Empty);
        lines.Add(AstraLang.Get("book-page-comparisons") + ":");
        foreach (var group in SightingComparison.Group(log.Observations))
        {
            lines.Add(AstraLang.Get("sighting-set", group.Number, group.Describe()));
        }

        lines.Add(string.Empty);
        lines.Add(AstraLang.Get("sightings-classify-hint"));

        return string.Join("\n", lines);
    }

    public static bool TryParseClass(string token, out SkyClass skyClass)
    {
        skyClass = token?.Trim().ToLowerInvariant() switch
        {
            "star" or "fixed" or "fixedstar" or "etoile" or "étoile" => SkyClass.FixedStar,
            "wanderer" or "planet" or "wandering" or "errant" or "planete" or "planète" => SkyClass.Wanderer,
            "comet" or "comete" or "comète" => SkyClass.Comet,
            _ => SkyClass.Unclassified
        };

        return skyClass != SkyClass.Unclassified;
    }

    /// <summary>
    /// Turns what the observer typed into the entries they meant: a set number from the listing, or
    /// a single entry by its own number.
    /// </summary>
    public static IReadOnlyList<long>? ResolveEntries(ObservationLog log, string token, out string error)
    {
        ArgumentNullException.ThrowIfNull(log);

        var trimmed = token?.Trim() ?? string.Empty;
        if (trimmed.StartsWith('#'))
        {
            if (!long.TryParse(trimmed[1..], out var recordId)
                || log.Observations.All(record => record.Id != recordId))
            {
                error = AstraLang.Get("sightings-no-entry", trimmed);
                return null;
            }

            error = string.Empty;
            return [recordId];
        }

        if (!int.TryParse(trimmed, out var setNumber))
        {
            error = AstraLang.Get("sightings-name-set");
            return null;
        }

        var group = SightingComparison.Group(log.Observations)
            .FirstOrDefault(candidate => candidate.Number == setNumber);
        if (group is null)
        {
            error = AstraLang.Get("sightings-no-set", setNumber);
            return null;
        }

        error = string.Empty;
        return group.Records.Select(record => record.Id).ToList();
    }
}
