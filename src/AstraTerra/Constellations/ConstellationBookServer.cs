using AstraTerra.Astronomy;
using AstraTerra.Commands;
using AstraTerra.Observation;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using AstraTerra.Infrastructure;

namespace AstraTerra.Constellations;

public sealed class ConstellationBookServer
{
    public const string ChannelName = "astraterraconstellationbook";

    private readonly Func<StarCatalog?> catalogProvider;
    private ICoreServerAPI? api;
    private IServerNetworkChannel? channel;

    public ConstellationBookServer(Func<StarCatalog?> catalogProvider)
    {
        this.catalogProvider = catalogProvider;
    }

    public void Register(ICoreServerAPI api)
    {
        this.api = api;
        channel = api.Network.RegisterChannel(ChannelName)
            .RegisterMessageType<ConstellationBookMutationPacket>()
            .RegisterMessageType<ConstellationBookResponsePacket>();
        channel.SetMessageHandler<ConstellationBookMutationPacket>(OnMutation);
    }

    private void OnMutation(IServerPlayer fromPlayer, ConstellationBookMutationPacket packet)
    {
        if (channel is null)
        {
            return;
        }

        // Every message built below goes back to this player, in their language.
        using var language = AstraLang.For(fromPlayer);
        var response = HandleMutation(fromPlayer, packet);
        channel.SendPacket(response, fromPlayer);
    }

    private ConstellationBookResponsePacket HandleMutation(IServerPlayer player, ConstellationBookMutationPacket packet)
    {
        var slot = ConstellationBookService.FindHeldBookSlot(player);
        if (slot?.Itemstack is null)
        {
            return Error(ConstellationBookService.HoldWritableBookMessage);
        }

        if (!ConstellationBookService.PlayerHasInkAndQuill(player))
        {
            return Error(AstraLang.Get("book-needs-ink"));
        }

        if (ConstellationBookMutationActions.IsPlanetAction(packet.Action))
        {
            return HandlePlanetMutation(slot, packet);
        }

        if (ConstellationBookMutationActions.IsObservationAction(packet.Action))
        {
            return HandleObservationMutation(slot, packet, player);
        }

        var wasConstellationBook = ConstellationBookService.IsConstellationBook(slot.Itemstack);
        var bookTitle = wasConstellationBook
            ? slot.Itemstack.Attributes.GetString(ConstellationBookService.VanillaTitleAttribute, null)
            : null;
        var journalRead = ConstellationBookService.ReadJournalResult(slot.Itemstack);
        if (journalRead.Status == ConstellationJournalReadStatus.Unreadable)
        {
            var titleForLog = string.IsNullOrWhiteSpace(bookTitle)
                ? ConstellationBookService.BookTitle
                : bookTitle;
            api?.Logger.Error(
                "AstraTerra refused to edit unreadable constellation book '{0}' "
                + "(journalJsonLength={1}): {2}",
                titleForLog,
                journalRead.JsonLength,
                journalRead.Exception);
            return Error(AstraLang.Get("book-unreadable"));
        }

        var journal = journalRead.Journal ?? new ConstellationJournal();
        var legacyMigrationAccepted = false;

        if (!wasConstellationBook && TryReadLegacyJournal(packet.LegacyJournalJson, out var legacyJournal))
        {
            journal = legacyJournal;
            legacyMigrationAccepted = true;
        }

        try
        {
            var result = ApplyMutation(journal, packet, player);
            if (!result.Success)
            {
                return Error(result.Message);
            }

            ConstellationBookService.WriteJournal(slot.Itemstack, journal, bookTitle);
            slot.MarkDirty();
            return new ConstellationBookResponsePacket
            {
                Success = true,
                Message = result.Message,
                PromptRenameConstellationId = result.PromptRenameConstellationId,
                LegacyMigrationAccepted = legacyMigrationAccepted
            };
        }
        catch (Exception exception)
        {
            return Error(AstraLang.Get("book-update-failed", exception.Message));
        }
    }

    /// <summary>
    /// Names a wanderer the observer has already picked out of their own sightings.
    /// </summary>
    /// <remarks>
    /// Naming is all that is left here. A wanderer used to enter this half of the book because the
    /// game recognised one near the crosshair; now it gets in only by being classified out of the
    /// ledger, so what arrives here is a body the observer has already concluded something about,
    /// and the only thing outstanding is what to call it.
    /// </remarks>
    private static ConstellationBookResponsePacket HandlePlanetMutation(
        ItemSlot slot,
        ConstellationBookMutationPacket packet)
    {
        if (string.IsNullOrWhiteSpace(packet.PlanetId))
        {
            return Error(AstraLang.Get("book-no-planet"));
        }

        if (slot.Itemstack is not { } stack)
        {
            return Error(ConstellationBookService.HoldWritableBookMessage);
        }

        try
        {
            var journal = ConstellationBookService.ReadPlanetJournalOrEmpty(stack);
            if (packet.Action == ConstellationBookMutationActions.CreditPlanet)
            {
                var credited = journal.Credit(packet.PlanetId, packet.Name);
                ConstellationBookService.WritePlanetJournal(stack, journal);
                slot.MarkDirty();
                return new ConstellationBookResponsePacket
                {
                    Success = true,
                    Message = string.IsNullOrWhiteSpace(credited.DiscoveredBy)
                        ? AstraLang.Get("book-credit-cleared", journal.DisplayName(packet.PlanetId))
                        : AstraLang.Get("book-planet-found-by", journal.DisplayName(packet.PlanetId), credited.DiscoveredBy)
                };
            }

            var record = journal.Rename(packet.PlanetId, packet.Name);

            ConstellationBookService.WritePlanetJournal(stack, journal);
            slot.MarkDirty();
            return new ConstellationBookResponsePacket
            {
                Success = true,
                Message = string.IsNullOrWhiteSpace(record.Name)
                    ? AstraLang.Get("book-planet-name-cleared")
                    : AstraLang.Get("book-planet-named", record.Name)
            };
        }
        catch (Exception exception)
        {
            return Error(AstraLang.Get("book-planet-update-failed", exception.Message));
        }
    }

    /// <summary>
    /// Writes a sighting into the ledger, leaving the figures and the wanderers alone.
    /// </summary>
    /// <remarks>
    /// Nothing is checked against the sky model, because there is nothing to check: the observer
    /// reports where they pointed and what the scale read, and the book's job is to keep that
    /// faithfully rather than to grade it. The angles are truncated to the instrument's resolution
    /// on the way in, so a fine reading cannot be smuggled in by a crude instrument.
    /// </remarks>
    private static ConstellationBookResponsePacket HandleObservationMutation(
        ItemSlot slot,
        ConstellationBookMutationPacket packet,
        IServerPlayer player)
    {
        if (slot.Itemstack is not { } stack)
        {
            return Error(ConstellationBookService.HoldWritableBookMessage);
        }

        if (packet.Action == ConstellationBookMutationActions.ClassifySighting)
        {
            return HandleClassifySighting(slot, stack, packet, player);
        }

        if (!double.IsFinite(packet.AltitudeDeg) || !double.IsFinite(packet.AzimuthDeg))
        {
            return Error(AstraLang.Get("book-sighting-no-angle"));
        }

        try
        {
            var log = ConstellationBookService.ReadObservationLogOrEmpty(stack);
            var record = log.Record(
                packet.AltitudeDeg,
                packet.AzimuthDeg,
                double.IsFinite(packet.VisualMagnitude) ? packet.VisualMagnitude : null,
                packet.Day,
                packet.Hour,
                packet.LatitudeDeg,
                packet.ResolutionDeg > 0.0 ? packet.ResolutionDeg : InstrumentResolution.BrassSextantDeg,
                double.IsFinite(packet.SiderealAngleDeg) ? packet.SiderealAngleDeg : null,
                double.IsFinite(packet.LongitudeDeg) ? packet.LongitudeDeg : null);

            ConstellationBookService.WriteObservationLog(stack, log);
            slot.MarkDirty();
            return new ConstellationBookResponsePacket
            {
                Success = true,
                Message = AstraLang.Get("book-sighting-written", record.Id, record.Describe())
            };
        }
        catch (Exception exception)
        {
            return Error(AstraLang.Get("book-sighting-failed", exception.Message));
        }
    }

    /// <summary>
    /// Writes down what the observer concluded a set of sightings was.
    /// </summary>
    /// <remarks>
    /// The conclusion is taken at face value. Nothing here checks it against the sky, because a
    /// classification that the game has already validated is not a discovery — it is a quiz with the
    /// answer printed underneath. Being wrong is allowed, and it shows up later as an instrument
    /// that forecasts badly from the record it was given.
    /// </remarks>
    private static ConstellationBookResponsePacket HandleClassifySighting(
        ItemSlot slot,
        ItemStack stack,
        ConstellationBookMutationPacket packet,
        IServerPlayer player)
    {
        if (packet.RecordIds.Length == 0)
        {
            return Error(AstraLang.Get("book-claim-which"));
        }

        if (!Enum.IsDefined(typeof(SkyClass), packet.SkyClass) || (SkyClass)packet.SkyClass == SkyClass.Unclassified)
        {
            return Error(AstraLang.Get("book-claim-what"));
        }

        try
        {
            var log = ConstellationBookService.ReadObservationLogOrEmpty(stack);
            var boundId = (SkyClass)packet.SkyClass == SkyClass.Wanderer ? packet.PlanetId : null;
            var claim = log.Claim((SkyClass)packet.SkyClass, packet.Name, packet.RecordIds, packet.Day, boundId);

            ConstellationBookService.WriteObservationLog(stack, log);

            // A conclusion the observer's own entries pinned to one wandering body earns its place
            // in the half of the book the instruments read, so their name for it is the name the
            // sky answers to. Unbound conclusions still stand; they just have nothing to aim with.
            // Whoever got there first is written down with it, taken from the player who sent the
            // conclusion rather than from anything the client claimed about itself.
            var bound = !string.IsNullOrWhiteSpace(claim.BoundId);
            if (bound)
            {
                var planets = ConstellationBookService.ReadPlanetJournalOrEmpty(stack);
                planets.Rename(claim.BoundId!, claim.Name, player.PlayerName);
                ConstellationBookService.WritePlanetJournal(stack, planets);
            }

            slot.MarkDirty();
            return new ConstellationBookResponsePacket
            {
                Success = true,
                Message = AstraLang.Get(
                              "book-claim-written",
                              SightingClaim.Describe(claim.Class).ToLowerInvariant(),
                              claim.DisplayName,
                              claim.Provenance)
                          + (bound ? " " + AstraLang.Get("book-claim-bound") : string.Empty),

                // Concluding that something is a wanderer is the moment the observer has earned the
                // right to name it, so that is when the book asks. Naming stays optional: an
                // unnamed conclusion still stands, and classifying again is how it gets renamed.
                PromptNamePlanetId = bound && string.IsNullOrWhiteSpace(claim.Name)
                    ? claim.BoundId!
                    : string.Empty
            };
        }
        catch (Exception exception)
        {
            return Error(AstraLang.Get("book-claim-failed", exception.Message));
        }
    }

    private MutationResult ApplyMutation(
        ConstellationJournal journal,
        ConstellationBookMutationPacket packet,
        IServerPlayer player)
    {
        switch (packet.Action)
        {
            case ConstellationBookMutationActions.AddEdge:
                return AddEdge(journal, packet.StartHip, packet.EndHip, player.PlayerName);
            case ConstellationBookMutationActions.Rename:
                return Rename(journal, packet.ConstellationId, packet.Name);
            case ConstellationBookMutationActions.CreditConstellation:
                return Credit(journal, packet.ConstellationId, packet.Name);
            case ConstellationBookMutationActions.RemoveEdge:
                return RemoveEdge(journal, packet.ConstellationId, packet.StartHip, packet.EndHip);
            case ConstellationBookMutationActions.Delete:
                return Delete(journal, packet.ConstellationId);
            case ConstellationBookMutationActions.Build:
                return Build(journal, packet.Target, player.PlayerName);
            default:
                return MutationResult.Failure(AstraLang.Get("book-unknown-action"));
        }
    }

    private static MutationResult AddEdge(
        ConstellationJournal journal,
        int startHip,
        int endHip,
        string? drawnBy)
    {
        if (startHip == endHip)
        {
            return MutationResult.Failure(AstraLang.Get("constellation-two-stars"));
        }

        var createsNewConstellation = !journal.Constellations.Any(record =>
            record.Edges.Any(edge => edge.A == startHip || edge.A == endHip || edge.B == startHip || edge.B == endHip));
        var record = journal.AddEdgeAndMerge(startHip, endHip, drawnBy);
        return MutationResult.SuccessResult(
            AstraLang.Get("constellation-connected", startHip, endHip, record.Id),
            createsNewConstellation ? record.Id : 0);
    }

    private static MutationResult Rename(ConstellationJournal journal, int constellationId, string name)
    {
        var record = journal.Constellations.FirstOrDefault(record => record.Id == constellationId);
        if (record is null)
        {
            return MutationResult.Failure(AstraLang.Get("constellation-not-found", constellationId));
        }

        journal.Replace(record with { Name = string.IsNullOrWhiteSpace(name) ? null : name.Trim() });
        return MutationResult.SuccessResult(AstraLang.Get("constellation-named", record.Id));
    }

    /// <summary>
    /// Writes down who found a figure, in the observer's own words.
    /// </summary>
    /// <remarks>
    /// Any name at all is allowed. A figure can be credited to somebody who has never played here,
    /// to a whole expedition, or to nobody, because a book is a record of what its writer believes
    /// and there is nothing here for the server to check it against.
    /// </remarks>
    private static MutationResult Credit(ConstellationJournal journal, int constellationId, string name)
    {
        var record = journal.Constellations.FirstOrDefault(record => record.Id == constellationId);
        if (record is null)
        {
            return MutationResult.Failure(AstraLang.Get("constellation-not-found", constellationId));
        }

        var credit = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        journal.Replace(record with { DiscoveredBy = credit });
        var label = ConstellationBookService.FormatDisplayName(record);
        return MutationResult.SuccessResult(
            credit is null
                ? AstraLang.Get("book-credit-cleared", label)
                : AstraLang.Get("book-constellation-drawn-by", label, credit));
    }

    private static MutationResult RemoveEdge(ConstellationJournal journal, int constellationId, int startHip, int endHip)
    {
        var record = journal.Constellations.FirstOrDefault(record => record.Id == constellationId);
        if (record is null)
        {
            return MutationResult.Failure(AstraLang.Get("constellation-not-found", constellationId));
        }

        if (!record.Edges.Any(edge => edge.Matches(startHip, endHip)))
        {
            return MutationResult.Failure(AstraLang.Get("constellation-segment-not-found"));
        }

        journal.RemoveEdgeAndSplit(constellationId, startHip, endHip);
        return MutationResult.SuccessResult(AstraLang.Get("constellation-segment-removed", constellationId));
    }

    private static MutationResult Delete(ConstellationJournal journal, int constellationId)
    {
        if (!journal.Remove(constellationId))
        {
            return MutationResult.Failure(AstraLang.Get("constellation-not-found", constellationId));
        }

        return MutationResult.SuccessResult(AstraLang.Get("constellation-deleted", constellationId));
    }

    private MutationResult Build(ConstellationJournal journal, string target, string? drawnBy)
    {
        var service = new StarsCommandService(journal, catalog: catalogProvider(), drawnBy: drawnBy);
        var output = service.Build(target);
        return service.LastBuildSucceeded
            ? MutationResult.SuccessResult(output)
            : MutationResult.Failure(output);
    }

    private static bool TryReadLegacyJournal(string legacyJournalJson, out ConstellationJournal journal)
    {
        journal = new ConstellationJournal();
        if (string.IsNullOrWhiteSpace(legacyJournalJson))
        {
            return false;
        }

        try
        {
            var candidate = ConstellationPersistence.Deserialize(legacyJournalJson);
            if (candidate.Constellations.Count == 0)
            {
                return false;
            }

            journal = candidate;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static ConstellationBookResponsePacket Error(string message)
        => new()
        {
            Success = false,
            Message = message
        };

    private readonly record struct MutationResult(bool Success, string Message, int PromptRenameConstellationId)
    {
        public static MutationResult SuccessResult(string message, int promptRenameConstellationId = 0)
            => new(true, message, promptRenameConstellationId);

        public static MutationResult Failure(string message)
            => new(false, message, 0);
    }
}
