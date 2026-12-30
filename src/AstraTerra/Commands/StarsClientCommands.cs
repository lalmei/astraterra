using AstraTerra.Astronomy;
using AstraTerra.Client.Rendering;
using AstraTerra.Config;
using AstraTerra.Constellations;
using AstraTerra.Observation;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using AstraTerra.Infrastructure;

namespace AstraTerra.Commands;

public sealed class StarsClientCommands
{
    private readonly System.Func<ConstellationJournal, StarsCommandService> serviceFactory;
    private readonly ConstellationBookClient bookClient;
    private readonly AstraTerraConfig config;
    private readonly CometCatalog? cometCatalog;
    private readonly PlanetCatalog? planetCatalog;
    private int? selectedId;

    public StarsClientCommands(
        System.Func<ConstellationJournal, StarsCommandService> serviceFactory,
        ConstellationBookClient bookClient,
        AstraTerraConfig config,
        CometCatalog? cometCatalog = null,
        PlanetCatalog? planetCatalog = null)
    {
        this.serviceFactory = serviceFactory;
        this.bookClient = bookClient;
        this.config = config;
        this.cometCatalog = cometCatalog;
        this.planetCatalog = planetCatalog;
    }

    public void Register(ICoreClientAPI api)
    {
        api.ChatCommands.Create("stars")
            .WithDescription(AstraLang.Get("cmd-stars-desc"))
            .BeginSubCommand("list")
                .HandleWith(_ => TextCommandResult.Success(List()))
            .EndSubCommand()
            .BeginSubCommand("info")
                .WithArgs(api.ChatCommands.Parsers.Word("id|name"))
                .HandleWith(args => TextCommandResult.Success(Info(GetStringArg(args, 0))))
            .EndSubCommand()
            .BeginSubCommand("name")
                .WithArgs(api.ChatCommands.Parsers.Word("id|selected"), api.ChatCommands.Parsers.All("name"))
                .HandleWith(args =>
                {
                    var target = GetStringArg(args, 0);
                    var name = GetStringArg(args, 1);
                    return TextCommandResult.Success(Name(target, name));
                })
            .EndSubCommand()
            .BeginSubCommand("delete")
                .WithArgs(api.ChatCommands.Parsers.Word("id|name"))
                .HandleWith(args => TextCommandResult.Success(Delete(GetStringArg(args, 0))))
            .EndSubCommand()
            .BeginSubCommand("select")
                .WithArgs(api.ChatCommands.Parsers.Word("id|name"))
                .HandleWith(args => TextCommandResult.Success(Select(GetStringArg(args, 0))))
            .EndSubCommand()
            .BeginSubCommand("connect")
                .WithArgs(api.ChatCommands.Parsers.Word("hipA"), api.ChatCommands.Parsers.Word("hipB"))
                .HandleWith(args => TextCommandResult.Success(Connect(GetStringArg(args, 0), GetStringArg(args, 1))))
            .EndSubCommand()
            .BeginSubCommand("build")
                .WithArgs(api.ChatCommands.Parsers.Word("iau|name"))
                .HandleWith(args => TextCommandResult.Success(Build(GetStringArg(args, 0))))
            .EndSubCommand()
            .BeginSubCommand("sightings")
                .WithDescription(AstraLang.Get("cmd-sightings-desc"))
                .HandleWith(_ => TextCommandResult.Success(Sightings()))
            .EndSubCommand()
            .BeginSubCommand("classify")
                .WithDescription(AstraLang.Get("cmd-classify-desc"))
                .WithArgs(
                    api.ChatCommands.Parsers.Word("set|#entry"),
                    api.ChatCommands.Parsers.Word("star|wanderer|comet"),
                    api.ChatCommands.Parsers.OptionalAll("name"))
                .HandleWith(args => TextCommandResult.Success(
                    Classify(api, GetStringArg(args, 0), GetStringArg(args, 1), GetStringArg(args, 2))))
            .EndSubCommand()
            .BeginSubCommand("credit")
                .WithDescription(AstraLang.Get("cmd-credit-desc"))
                .WithArgs(
                    api.ChatCommands.Parsers.Word("constellation|wanderer"),
                    api.ChatCommands.Parsers.Word("id|selected|name"),
                    api.ChatCommands.Parsers.OptionalAll("discoverer"))
                .HandleWith(args => TextCommandResult.Success(
                    Credit(GetStringArg(args, 0), GetStringArg(args, 1), GetStringArg(args, 2))))
            .EndSubCommand()
            .BeginSubCommand("comets")
                .WithDescription(AstraLang.Get("cmd-comets-desc"))
                .HandleWith(_ => TextCommandResult.Success(Comets(api)))
            .EndSubCommand()
            .BeginSubCommand("debug")
                .HandleWith(_ => TextCommandResult.Success(Debug(api)))
            .EndSubCommand()
            .BeginSubCommand("daylight-stars")
                .WithArgs(api.ChatCommands.Parsers.Word("on|off"))
                .HandleWith(args => TextCommandResult.Success(SetDaylightStars(GetStringArg(args, 0))))
            .EndSubCommand()
            .BeginSubCommand("starfield")
                .WithArgs(api.ChatCommands.Parsers.Word("astraterra|both|vanilla"))
                .HandleWith(args => TextCommandResult.Success(SetStarfieldMode(api, GetStringArg(args, 0))))
            .EndSubCommand()
            .BeginSubCommand("solar-system")
                .WithDescription(AstraLang.Get("cmd-solarsystem-desc"))
                .WithArgs(api.ChatCommands.Parsers.Word("pixel|photo"))
                .HandleWith(args => TextCommandResult.Success(SetSolarSystemArt(api, GetStringArg(args, 0))))
            .EndSubCommand()
            .BeginSubCommand("moon")
                .WithDescription(AstraLang.Get("cmd-moon-desc"))
                .WithArgs(api.ChatCommands.Parsers.Word("pixel|photo|vanilla"))
                .HandleWith(args => TextCommandResult.Success(SetMoonArt(api, GetStringArg(args, 0))))
            .EndSubCommand()
            .BeginSubCommand("sky-grid")
                .WithArgs(api.ChatCommands.Parsers.Word("none|horizontal|equatorial|both"))
                .HandleWith(args => TextCommandResult.Success(SetSkyGridMode(api, GetStringArg(args, 0))))
            .EndSubCommand()
            .BeginSubCommand("calendar")
                .WithDescription(AstraLang.Get("cmd-calendar-desc"))
                .WithArgs(api.ChatCommands.Parsers.Word("full|clock|none"))
                .HandleWith(args => TextCommandResult.Success(SetCalendarDisplay(api, GetStringArg(args, 0))))
            .EndSubCommand()
            .BeginSubCommand("render")
                .WithDescription(AstraLang.Get("cmd-render-desc"))
                .WithArgs(
                    api.ChatCommands.Parsers.OptionalWord("stars|constellations|deepsky|meteors|comets|milkyway|all"),
                    api.ChatCommands.Parsers.OptionalWord("on|off"))
                .HandleWith(args => TextCommandResult.Success(SetRenderPath(api, GetStringArg(args, 0), GetStringArg(args, 1))))
            .EndSubCommand()
            .BeginSubCommand("perf")
                .WithDescription(AstraLang.Get("cmd-perf-desc"))
                .HandleWith(_ => TextCommandResult.Success(FrameCost()))
            .EndSubCommand();
    }

    private string Sightings()
    {
        if (!bookClient.HasHeldJournalBook())
        {
            return ConstellationBookService.HoldWritableBookMessage;
        }

        return SightingReport.Describe(bookClient.ReadCurrentObservationLogOrEmpty());
    }

    /// <summary>
    /// Records the observer's own reading of their entries. Nothing here weighs the conclusion
    /// against the sky: what the numbers show is on the page, and the call is theirs.
    /// </summary>
    private string Classify(ICoreClientAPI api, string target, string skyClass, string? name)
    {
        if (!bookClient.HasHeldJournalBook())
        {
            return ConstellationBookService.HoldWritableBookMessage;
        }

        if (!SightingReport.TryParseClass(skyClass, out var parsedClass))
        {
            return AstraLang.Get("cmd-classify-what");
        }

        var log = bookClient.ReadCurrentObservationLogOrEmpty();
        var entries = SightingReport.ResolveEntries(log, target, out var error);
        if (entries is null)
        {
            return error;
        }

        var planetId = parsedClass == SkyClass.Wanderer ? MatchWanderer(api, log, entries) : null;
        bookClient.SendClassifySighting(
            parsedClass,
            name,
            entries,
            (int)Math.Floor(api.World.Calendar.TotalDays),
            planetId);

        var written = string.Join(", ", entries.Select(id => $"#{id}"));
        return parsedClass == SkyClass.Wanderer && planetId is null
            ? AstraLang.Get("cmd-classify-wanderer-unsettled", written)
            : AstraLang.Get("cmd-classify-writing", written, skyClass.ToLowerInvariant());
    }

    /// <summary>
    /// Looks up which wandering body the observer's own entries fit, once they have said it wanders.
    /// </summary>
    private string? MatchWanderer(ICoreClientAPI api, ObservationLog log, IReadOnlyList<long> entries)
    {
        if (planetCatalog is null || planetCatalog.Planets.Count == 0)
        {
            return null;
        }

        var daysPerYear = Math.Max(1, api.World.Calendar.DaysPerYear);
        var candidates = planetCatalog.Planets
            .Select(planet => (
                planet.Id,
                Ephemeris: (ISkyEphemeris)new PlanetEphemeris(planet, planetCatalog.Observer, daysPerYear)))
            .ToList();

        return SightingIdentification.Match(
            log.Observations.Where(record => entries.Contains(record.Id)),
            candidates,
            Math.Max(1.0, api.World.Calendar.HoursPerDay));
    }

    private string Comets(ICoreClientAPI api)
        => CometReport.Describe(
            cometCatalog,
            api.World.Calendar.TotalDays,
            Math.Max(1, api.World.Calendar.DaysPerYear));

    private string List()
    {
        if (!bookClient.HasHeldJournalBook())
        {
            return ConstellationBookService.HoldWritableBookMessage;
        }

        return BuildService().List();
    }

    private string Info(string target)
    {
        if (!bookClient.HasHeldJournalBook())
        {
            return ConstellationBookService.HoldWrittenBookMessage;
        }

        return BuildService().Info(ResolveSelectedTarget(target));
    }

    private string Name(string target, string name)
    {
        if (!bookClient.CanMutate(out var message))
        {
            return message;
        }

        var id = BuildService().ResolveId(ResolveSelectedTarget(target));
        if (id is null)
        {
            return AstraLang.Get("constellation-not-found", target);
        }

        bookClient.SendRename(id.Value, name);
        return AstraLang.Get("cmd-rename-requested");
    }

    /// <summary>
    /// Writes down who found something, in the observer's own words.
    /// </summary>
    /// <remarks>
    /// The name is not checked against anybody who plays here, and it is not meant to be. A figure
    /// can be credited to a friend who has since stopped playing, to a whole expedition, or to a
    /// person who never existed, because the book records what its writer believes.
    /// </remarks>
    private string Credit(string kind, string target, string? discoverer)
    {
        if (!bookClient.CanMutate(out var message))
        {
            return message;
        }

        var trimmedKind = kind?.Trim().ToLowerInvariant();
        if (trimmedKind is "wanderer" or "planet" or "wandering")
        {
            var planetId = ResolvePlanetId(target);
            if (planetId is null)
            {
                return AstraLang.Get("cmd-credit-no-wanderer", target);
            }

            bookClient.SendCreditPlanet(planetId, discoverer);
            return AstraLang.Get("cmd-credit-requested");
        }

        if (trimmedKind is not ("constellation" or "figure"))
        {
            return AstraLang.Get("cmd-credit-what");
        }

        var id = BuildService().ResolveId(ResolveSelectedTarget(target));
        if (id is null)
        {
            return AstraLang.Get("constellation-not-found", target);
        }

        bookClient.SendCreditConstellation(id.Value, discoverer);
        return AstraLang.Get("cmd-credit-requested");
    }

    /// <summary>
    /// Finds a wanderer by the name the observer gave it, which is the only name the book ever shows.
    /// </summary>
    private string? ResolvePlanetId(string target)
    {
        var trimmed = target?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            return null;
        }

        var journal = bookClient.ReadCurrentPlanetJournalOrEmpty();
        return journal.Planets
            .FirstOrDefault(record => string.Equals(
                journal.DisplayName(record.PlanetId),
                trimmed,
                StringComparison.OrdinalIgnoreCase))
            ?.PlanetId;
    }

    private string Delete(string target)
    {
        if (!bookClient.CanMutate(out var message))
        {
            return message;
        }

        var id = BuildService().ResolveId(ResolveSelectedTarget(target));
        if (id is null)
        {
            return AstraLang.Get("constellation-not-found", target);
        }

        if (selectedId == id)
        {
            selectedId = null;
        }

        bookClient.SendDelete(id.Value);
        return AstraLang.Get("cmd-delete-requested");
    }

    private string Select(string target)
    {
        if (!bookClient.HasHeldJournalBook())
        {
            return ConstellationBookService.HoldWrittenBookMessage;
        }

        var id = BuildService().ResolveId(target);
        if (id is null)
        {
            return AstraLang.Get("constellation-not-found", target);
        }

        selectedId = id;
        return AstraLang.Get("constellation-selected", id);
    }

    private string Connect(string firstHipId, string secondHipId)
    {
        if (!bookClient.CanMutate(out var message))
        {
            return message;
        }

        if (!int.TryParse(firstHipId, out var first) || !int.TryParse(secondHipId, out var second))
        {
            return AstraLang.Get("constellation-hip-whole");
        }

        if (first == second)
        {
            return AstraLang.Get("constellation-two-stars");
        }

        bookClient.SendAddEdge(first, second);
        return AstraLang.Get("cmd-connect-requested");
    }

    private string Build(string target)
    {
        if (!bookClient.CanMutate(out var message))
        {
            return message;
        }

        if (string.IsNullOrWhiteSpace(target))
        {
            return AstraLang.Get("cmd-build-usage");
        }

        bookClient.SendBuild(target);
        return AstraLang.Get("cmd-build-requested");
    }

    private string Debug(ICoreClientAPI api)
    {
        var debug = BuildService().Debug();
        // Sky exposure is reported here so "I can/cannot see stars from this spot" comes back as
        // numbers rather than a screenshot to be guessed at.
        var exposure = SkyExposure.Describe(api);
        var line = $"{debug}; {exposure}";
        return selectedId is null ? line : $"{line}; selectedBookConstellation={selectedId}";
    }

    private StarsCommandService BuildService()
        => serviceFactory(bookClient.ReadCurrentJournalOrEmpty());

    private string ResolveSelectedTarget(string target)
        => string.Equals(target, "selected", StringComparison.OrdinalIgnoreCase) && selectedId is { } id
            ? id.ToString()
            : target;

    private static string SetDaylightStars(string value)
    {
        return TryParseToggle(value, out var enabled)
            ? SkyStarSunMoonRenderer.SetForceDaylightStars(enabled)
            : AstraLang.Get("cmd-usage", ".stars daylight-stars on|off");
    }

    private string SetStarfieldMode(ICoreClientAPI api, string value)
    {
        if (!StarfieldModeParser.TryParse(value, out var mode))
        {
            return AstraLang.Get("cmd-usage", ".stars starfield astraterra|both|vanilla");
        }

        config.StarfieldMode = StarfieldModeParser.ToConfigValue(mode);
        AstraTerraConfigLoader.Store(api, config);
        api.Logger.Notification("AstraTerra starfield mode changed: mode={0}", config.StarfieldMode);

        return mode switch
        {
            StarfieldMode.Both => AstraLang.Get("cmd-starfield-both"),
            StarfieldMode.Vanilla => AstraLang.Get("cmd-starfield-vanilla"),
            _ => AstraLang.Get("cmd-starfield-catalog")
        };
    }

    /// <summary>
    /// Swaps the art the planets and their moons are drawn from. Nothing about where they are or how
    /// wide they draw changes: the two sets are cut to the same convention, so this is the pictures
    /// and only the pictures. The moon overhead is its own setting.
    /// </summary>
    private string SetSolarSystemArt(ICoreClientAPI api, string value)
    {
        if (!SolarSystemArtStyleParser.TryParse(value, out var style))
        {
            return AstraLang.Get("cmd-usage", ".stars solar-system pixel|photo");
        }

        config.SolarSystemArt = SolarSystemArtStyleParser.ToConfigValue(style);
        AstraTerraConfigLoader.Store(api, config);
        api.Logger.Notification("AstraTerra solar system art changed: art={0}", config.SolarSystemArt);

        return style switch
        {
            SolarSystemArtStyle.Photo =>
                AstraLang.Get("cmd-solarsystem-photo"),
            _ => AstraLang.Get("cmd-solarsystem-pixel")
        };
    }

    /// <summary>
    /// Swaps the picture the moon overhead is drawn from, or puts Vintage Story's own disc back.
    /// The planets keep whatever <c>.stars solar-system</c> chose.
    /// </summary>
    private string SetMoonArt(ICoreClientAPI api, string value)
    {
        if (!MoonArtStyleParser.TryParse(value, out var style))
        {
            return AstraLang.Get("cmd-usage", ".stars moon pixel|photo|vanilla");
        }

        config.MoonArt = MoonArtStyleParser.ToConfigValue(style);
        AstraTerraConfigLoader.Store(api, config);
        api.Logger.Notification("AstraTerra moon art changed: art={0}", config.MoonArt);

        return style switch
        {
            MoonArtStyle.Photo => AstraLang.Get("cmd-moon-photo"),
            MoonArtStyle.Vanilla => AstraLang.Get("cmd-moon-vanilla"),
            _ => AstraLang.Get("cmd-moon-pixel")
        };
    }

    private string SetSkyGridMode(ICoreClientAPI api, string value)
    {
        if (!SkyGridModeParser.TryParse(value, out var mode))
        {
            return AstraLang.Get("cmd-usage", ".stars sky-grid none|horizontal|equatorial|both");
        }

        config.SkyGridMode = SkyGridModeParser.ToConfigValue(mode);
        AstraTerraConfigLoader.Store(api, config);
        api.Logger.Notification("AstraTerra sky coordinate grid changed: mode={0}", config.SkyGridMode);

        return mode switch
        {
            SkyGridMode.Horizontal => AstraLang.Get("cmd-grid-horizontal"),
            SkyGridMode.Equatorial => AstraLang.Get("cmd-grid-equatorial"),
            SkyGridMode.Both => AstraLang.Get("cmd-grid-both"),
            _ => AstraLang.Get("cmd-grid-none")
        };
    }

    /// <summary>
    /// Turns vanilla's date down, which is what makes the disc's year worth measuring. Saved,
    /// because it is a decision about the game rather than a measurement.
    /// </summary>
    private string SetCalendarDisplay(ICoreClientAPI api, string value)
    {
        if (!CalendarDisplayParser.TryParse(value, out var display))
        {
            return AstraLang.Get("cmd-usage", ".stars calendar full|clock|none");
        }

        if (!config.TryChooseCalendarDisplay(display))
        {
            return AstraLang.Get("cmd-calendar-locked");
        }

        AstraTerraConfigLoader.Store(api, config);
        api.Logger.Notification("AstraTerra vanilla calendar display changed: mode={0}", config.CalendarDisplay);

        return display switch
        {
            CalendarDisplay.Clock => AstraLang.Get("cmd-calendar-clock"),
            CalendarDisplay.None => AstraLang.Get("cmd-calendar-none"),
            _ => AstraLang.Get("cmd-calendar-full")
        };
    }

    /// <summary>
    /// Reports the last finished frame-cost window in chat.
    /// </summary>
    /// <remarks>
    /// The same line the debug log carries, put where a player can read it without leaving the game.
    /// The point of it is the share: AstraTerra's milliseconds next to the frame's, which is what
    /// says whether a frame-rate complaint belongs to this mod at all.
    /// </remarks>
    private static string FrameCost()
    {
        if (RenderCostLog.Latest is not { } report)
        {
            return AstraLang.Get("cmd-perf-none", RenderCostLog.ReportIntervalSeconds);
        }

        return AstraLang.Get("cmd-perf-report", RenderCostLog.Describe(report));
    }

    /// <summary>
    /// Switches one rendering path off so its cost shows up as a difference in the sky-cost log line.
    /// Deliberately session-scoped and unsaved: it is a measurement tool, not a setting.
    /// </summary>
    private static string SetRenderPath(ICoreClientAPI api, string? path, string? state)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return AstraLang.Get("cmd-render-paths-usage", SkyRenderPaths.Describe());
        }

        if (!SkyRenderPathParser.TryParse(path, out var parsedPath))
        {
            return AstraLang.Get("cmd-usage", ".stars render stars|constellations|deepsky|meteors|comets|milkyway|all on|off");
        }

        if (string.IsNullOrWhiteSpace(state) || !TryParseToggle(state, out var enabled))
        {
            return AstraLang.Get("cmd-usage", ".stars render stars|constellations|deepsky|meteors|comets|milkyway|all on|off");
        }

        SkyRenderPaths.Set(parsedPath, enabled);
        api.Logger.Notification("AstraTerra sky render path changed: {0}", SkyRenderPaths.Describe());

        return AstraLang.Get("cmd-render-paths", SkyRenderPaths.Describe(), SkyStarSunMoonRenderer.SkyDrawLogIntervalSeconds);
    }

    private static bool TryParseToggle(string value, out bool enabled)
    {
        switch (value.Trim().ToLowerInvariant())
        {
            case "on":
            case "true":
            case "yes":
            case "1":
                enabled = true;
                return true;
            case "off":
            case "false":
            case "no":
            case "0":
                enabled = false;
                return true;
            default:
                enabled = false;
                return false;
        }
    }

    /// <summary>
    /// Reads one parsed argument. Counts the parsers rather than asking for
    /// <see cref="TextCommandCallingArgs.ArgCount"/>: an "all the rest" parser reports its own
    /// count as -1, which drags that total below zero and would hide every argument on any
    /// subcommand that ends in a free-text name.
    /// </summary>
    private static string GetStringArg(TextCommandCallingArgs args, int index)
    {
        return index < args.Parsers.Count ? args[index]?.ToString() ?? string.Empty : string.Empty;
    }
}
