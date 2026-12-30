using AstraTerra.Astronomy;
using AstraTerra.Constellations;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;
using AstraTerra.Infrastructure;

namespace AstraTerra.Commands;

public sealed class StarsServerCommands
{
    private readonly Func<StarCatalog?> catalogProvider;
    private readonly Func<PlanetCatalog?> planetProvider;
    private ICoreServerAPI? api;

    public StarsServerCommands(Func<StarCatalog?> catalogProvider)
        : this(catalogProvider, () => null)
    {
    }

    public StarsServerCommands(Func<StarCatalog?> catalogProvider, Func<PlanetCatalog?> planetProvider)
    {
        this.catalogProvider = catalogProvider;
        this.planetProvider = planetProvider;
    }

    public void Register(ICoreServerAPI api)
    {
        this.api = api;
        api.ChatCommands.Create("stars")
            .WithDescription(AstraLang.Get("srv-stars-desc"))
            .RequiresPrivilege(Privilege.chat)
            .HandleWith(args => Answer(args, () => AstraLang.Get("srv-stars-help")))
            .BeginSubCommand("debug")
                .HandleWith(args => Answer(args, DebugStatus))
            .EndSubCommand()
            .BeginSubCommand("goto-lat")
                .RequiresPrivilege(Privilege.tp)
                .RequiresPlayer()
                .WithArgs(api.ChatCommands.Parsers.Word("degrees"))
                .HandleWith(args => Answer(args, () => GotoLatitude(args)))
            .EndSubCommand()
            .BeginSubCommand("give-catalog")
                .RequiresPrivilege(Privilege.give)
                .RequiresPlayer()
                .HandleWith(args => Answer(args, () => GiveCatalog(args)))
            .EndSubCommand()
            .BeginSubCommand("give-zodiac")
                .RequiresPrivilege(Privilege.give)
                .RequiresPlayer()
                .HandleWith(args => Answer(args, () => GiveZodiac(args)))
            .EndSubCommand()
            .BeginSubCommand("give-wanderers")
                .RequiresPrivilege(Privilege.give)
                .RequiresPlayer()
                .HandleWith(args => Answer(args, () => GivePlanetCatalog(args)))
            .EndSubCommand();
    }

    /// <summary>Builds a command's answer in the language of whoever typed it.</summary>
    private static TextCommandResult Answer(TextCommandCallingArgs args, Func<string> answer)
    {
        using var language = AstraLang.For(args.LanguageCode);
        return TextCommandResult.Success(answer());
    }

    private string DebugStatus()
    {
        var catalog = catalogProvider();
        if (catalog is null)
        {
            return AstraLang.Get("srv-debug-not-loaded");
        }

        return AstraLang.Get("srv-debug-loaded", catalog.Stars.Count, catalog.GuideGroups.Count, catalog.SkyCultures.Count);
    }

    private string GotoLatitude(TextCommandCallingArgs args)
    {
        if (api is null)
        {
            return AstraLang.Get("srv-not-ready");
        }

        if (!double.TryParse(args[0]?.ToString(), out var targetLatitudeDeg))
        {
            return AstraLang.Get("srv-goto-usage");
        }

        targetLatitudeDeg = Math.Clamp(targetLatitudeDeg, -90.0, 90.0);
        var latitudeProvider = api.World.Calendar.OnGetLatitude;
        if (latitudeProvider is null)
        {
            return AstraLang.Get("srv-goto-no-latitude");
        }

        var player = args.Caller.Player;
        var position = player.Entity.Pos;
        var targetZ = LatitudeTeleportPlanner.FindNearestZForLatitude(
            targetLatitudeDeg,
            position.Z,
            minZ: 0,
            maxZ: api.WorldManager.MapSizeZ - 1,
            z => LatitudeMapper.MapClimateLatitude(latitudeProvider(z)));
        var targetX = Math.Clamp(position.X, 0, api.WorldManager.MapSizeX - 1);
        var surfaceY = api.WorldManager.GetSurfacePosY((int)Math.Round(targetX), (int)Math.Round(targetZ));
        var targetY = Math.Max(position.InternalY, (surfaceY ?? api.World.SeaLevel) + 3.0);

        player.Entity.TeleportToDouble(targetX, targetY, targetZ, () => { });

        var actualLatitude = LatitudeMapper.MapClimateLatitude(latitudeProvider(targetZ));
        return AstraLang.Get("srv-goto-done", actualLatitude, targetLatitudeDeg, targetX, targetY, targetZ);
    }

    private string GiveCatalog(TextCommandCallingArgs args)
        => GivePreparedBook(
            args,
            ConstellationBookService.StarCatalogTitle,
            ConstellationPreparedBooks.CreateStarCatalog);

    private string GiveZodiac(TextCommandCallingArgs args)
        => GivePreparedBook(
            args,
            ConstellationBookService.ZodiacTitle,
            ConstellationPreparedBooks.CreateZodiac);

    /// <summary>
    /// Hands over a book that already names every planet, so development and creative play can skip
    /// identifying them one at a time.
    /// </summary>
    private string GivePlanetCatalog(TextCommandCallingArgs args)
    {
        if (api is null)
        {
            return AstraLang.Get("srv-not-ready");
        }

        var planets = planetProvider();
        if (planets is null)
        {
            return AstraLang.Get("srv-give-no-planets", ConstellationBookService.PlanetCatalogTitle);
        }

        ItemStack stack;
        try
        {
            stack = ConstellationPreparedBooks.CreatePlanetCatalog(api, planets);
        }
        catch (Exception exception)
        {
            return AstraLang.Get("srv-give-failed", ConstellationBookService.PlanetCatalogTitle, exception.Message);
        }

        var named = ConstellationBookService.ReadPlanetJournalOrEmpty(stack).Planets.Count;
        if (!args.Caller.Player.InventoryManager.TryGiveItemstack(stack, true))
        {
            return AstraLang.Get("srv-give-no-room", ConstellationBookService.PlanetCatalogTitle);
        }

        return AstraLang.Get("srv-give-planets-done", ConstellationBookService.PlanetCatalogTitle, named);
    }

    private string GivePreparedBook(
        TextCommandCallingArgs args,
        string bookTitle,
        System.Func<ICoreAPI, StarCatalog, ItemStack> createBook)
    {
        if (api is null)
        {
            return AstraLang.Get("srv-not-ready");
        }

        var catalog = catalogProvider();
        if (catalog is null)
        {
            return AstraLang.Get("srv-give-no-catalog", bookTitle);
        }

        ItemStack stack;
        try
        {
            stack = createBook(api, catalog);
        }
        catch (Exception exception)
        {
            return AstraLang.Get("srv-give-failed", bookTitle, exception.Message);
        }

        var constellationCount = ConstellationBookService.ReadJournalOrEmpty(stack).Constellations.Count;
        if (!args.Caller.Player.InventoryManager.TryGiveItemstack(stack, true))
        {
            return AstraLang.Get("srv-give-no-room", bookTitle);
        }

        return AstraLang.Get("srv-give-book-done", bookTitle, constellationCount);
    }
}
