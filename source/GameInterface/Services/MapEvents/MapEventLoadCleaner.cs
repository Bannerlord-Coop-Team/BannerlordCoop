using Coop.Api.Messaging;
using GameInterface.Registry.Auto;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using HarmonyLib;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;

namespace GameInterface.Services.MapEvents;

public interface IMapEventLoadCleaner
{
    // Finalizes loaded player battles and releases every party still linked to a battle that already ended.
    void CleanUpLoadedMapEvents();

    // Whether a party in this loaded battle has a health record from it, so CleanUpLoadedMapEvents will end it as practice.
    bool IsSavedPracticeBattle(MapEvent mapEvent);

    // Releases every party still linked to a battle that already ended, and returns them with the ids
    // of the battles that failed to release. Also run live by coop.unstuck.
    (PartyBase[] ReleasedParties, string[] FailedMapEventIds) ReleaseEndedMapEventLinks();

    // Releases the parties of a battle whose finalize threw after it already ended, and publishes its end for the clients.
    void ReleaseFailedFinalization(MapEvent mapEvent);
}

internal sealed class MapEventLoadCleaner : IMapEventLoadCleaner
{
    // Not the property, because on the server its getter postfix logs an error and builds a tracker when it reads null,
    // and the setter's AutoSync prefix reads that getter.
    private static readonly AccessTools.FieldRef<MapEvent, TroopUpgradeTracker> TrackerField =
        AccessTools.FieldRefAccess<MapEvent, TroopUpgradeTracker>("<TroopUpgradeTracker>k__BackingField");

    private readonly ILogger logger;
    private readonly IMessageBroker messageBroker;
    private readonly IPlayerManager playerManager;
    private readonly IObjectManager objectManager;
    private readonly IStalledMapEventResolver stalledMapEventResolver;
    private readonly IPracticeBattleRegistry practiceBattleRegistry;
    private readonly IPracticeBattleHealth practiceBattleHealth;

    public MapEventLoadCleaner(
        ILogger logger,
        IMessageBroker messageBroker,
        IPlayerManager playerManager,
        IObjectManager objectManager,
        IStalledMapEventResolver stalledMapEventResolver,
        IPracticeBattleRegistry practiceBattleRegistry,
        IPracticeBattleHealth practiceBattleHealth)
    {
        this.logger = logger;
        this.messageBroker = messageBroker;
        this.playerManager = playerManager;
        this.objectManager = objectManager;
        this.stalledMapEventResolver = stalledMapEventResolver;
        this.practiceBattleRegistry = practiceBattleRegistry;
        this.practiceBattleHealth = practiceBattleHealth;
    }

    public void CleanUpLoadedMapEvents()
    {
        if (Campaign.Current?.MapEventManager == null)
            return;

        // The session file is written before the campaign save. After a save that broke off, it can know a party in a battle
        // that this campaign doesn't have, or that the party isn't in yet.
        var practiceBattles = MarkLoadedPracticeBattles();
        practiceBattleHealth.KeepOnlyRecordsOf(practiceBattles.Keys);

        foreach (var mapEvent in GetLoadedPlayerMapEvents())
        {
            CleanUpLoadedPlayerMapEvent(mapEvent);
        }

        // MapEventPatches kept the game from ending these, so one that failed its cleanup must not go on. Released below.
        foreach (var battle in practiceBattles.Values.Where(mapEvent => !mapEvent.IsFinalized))
        {
            battle.State = MapEventState.WaitingRemoval;
        }

        // A save can hold an AI battle left with no healthy troops on one side, which nothing ends on its own.
        stalledMapEventResolver.ResolveStalledMapEvents();
        ReleaseEndedMapEventLinks();

        GiveBackHealth(practiceBattles.Keys);
    }

    // The save doesn't keep the practice mark, so a battle with a recorded party is marked again before the load ends it.
    // Returns the parties that get their health back, each with its battle.
    private Dictionary<PartyBase, MapEvent> MarkLoadedPracticeBattles()
    {
        var loadedBattles = GetLoadedMapEvents();
        var practiceBattles = new Dictionary<PartyBase, MapEvent>();
        foreach (var party in GetRecordedParties())
        {
            var battle = loadedBattles.FirstOrDefault(loaded => IsRecordedIn(party, loaded));
            if (battle == null) continue;

            practiceBattleRegistry.Mark(battle);
            practiceBattles[party] = battle;
        }

        return practiceBattles;
    }

    public bool IsSavedPracticeBattle(MapEvent mapEvent) => GetRecordedParties().Any(party => IsRecordedIn(party, mapEvent));

    private IEnumerable<PartyBase> GetRecordedParties() =>
        Campaign.Current.CampaignObjectManager.MobileParties
            .Where(party => party?.Party != null)
            .Select(party => party.Party)
            .Where(practiceBattleHealth.HasRecord);

    private bool IsRecordedIn(PartyBase party, MapEvent battle) => practiceBattleHealth.HasRecordFrom(party, battle) && IsIn(party, battle);

    // Also the battles the map event manager no longer lists, which only their parties still link to.
    private static MapEvent[] GetLoadedMapEvents() =>
        Campaign.Current.MapEventManager.MapEvents
            .Concat(GetLinkedParties().Select(party => party.MapEvent))
            .Distinct()
            .ToArray();

    // A battle can still list a party that lost its link to it. The cleanup repairs that link later.
    private static bool IsIn(PartyBase party, MapEvent battle) =>
        party.MapEvent != null ? party.MapEvent == battle : GetListedParties(battle).Contains(party);

    // Covers the parties whose practice battle could not be cleaned up the normal way.
    private void GiveBackHealth(IEnumerable<PartyBase> practiceParties)
    {
        foreach (var party in practiceParties)
        {
            practiceBattleHealth.GiveBack(party);
        }

        // Also the records of parties that are gone.
        practiceBattleHealth.ForgetAll();
    }

    // Each stage is caught on its own, so one broken battle cannot stop the server from starting.
    private void CleanUpLoadedPlayerMapEvent(MapEvent mapEvent)
    {
        var repaired = TryStage(mapEvent, "party link repair", () =>
        {
            var (repairedLinks, removedEntries) = RepairPartySideLinks(mapEvent);
            if (repairedLinks > 0 || removedEntries > 0)
            {
                logger.Warning(
                    "Repaired {RepairedLinkCount} party-side links and removed {RemovedEntryCount} stale or duplicate participants from loaded map event {MapEventId} before finalization",
                    repairedLinks,
                    removedEntries,
                    mapEvent.StringId);
            }
        });
        // A failed repair skips the finalize and release, which would act on broken links
        if (!repaired) return;
        if (!TryStage(mapEvent, "party collection", () => CollectPlayerMapEventParties(mapEvent), out var parties)) return;

        TryStage(mapEvent, "finalize", () =>
        {
            RestoreUnsavedStateIfUnlisted(mapEvent);
            FinalizeOrRepairEvent(mapEvent);
        });

        TryStage(mapEvent, "party release", () =>
        {
            // Player-led armies stay together, PlayerPartyVisibilityHandler parks the offline leader on MapEventFinalized
            foreach (var mobileParty in parties)
            {
                if (mobileParty.IsActive && !mobileParty.IsPlayerParty())
                    mobileParty.ResetNavigationToHold();
            }
        });
    }

    // Runs one cleanup stage of a loaded player battle and logs its failure instead of throwing.
    private bool TryStage<T>(MapEvent mapEvent, string stage, Func<T> action, out T result)
    {
        try
        {
            result = action();
            return true;
        }
        catch (Exception e)
        {
            logger.Error(e, "Loaded player map event {MapEventId} failed its {Stage}", mapEvent.StringId, stage);
            result = default;
            return false;
        }
    }

    private bool TryStage(MapEvent mapEvent, string stage, Action action) =>
        TryStage(mapEvent, stage, () => { action(); return true; }, out _);

    // Collected before the finalize detaches the parties, so the release still knows which ones fought.
    private static MobileParty[] CollectPlayerMapEventParties(MapEvent mapEvent) =>
        mapEvent.InvolvedParties
            .Where(party => party.IsMobile && party.MobileParty.IsActive)
            .Select(party => party.MobileParty)
            .Distinct()
            .ToArray();

    // The event's sides can list a party that holds no link to it; detaching releases that party as well.
    private static PartyBase[] CollectReleaseCandidates(MapEvent mapEvent, IEnumerable<PartyBase> linkedParties) =>
        linkedParties.Concat(GetListedParties(mapEvent)).Distinct().ToArray();

    private static IEnumerable<PartyBase> GetListedParties(MapEvent mapEvent) =>
        (mapEvent._sides ?? Array.Empty<MapEventSide>())
            .Where(side => side != null)
            .SelectMany(side => side.Parties)
            .Select(mapEventParty => mapEventParty?.Party)
            .Where(party => party != null);

    // A save can hold parties still linked to a battle that already ended (finalized, or no longer
    // in the map event manager). Nothing ends that battle again, so the party never moves again and
    // the map shows an empty 0/0 battle. Covers AI parties too, not only player battles.
    public (PartyBase[] ReleasedParties, string[] FailedMapEventIds) ReleaseEndedMapEventLinks()
    {
        var releasedParties = new List<PartyBase>();
        var failedMapEventIds = new List<string>();
        var liveMapEvents = new HashSet<MapEvent>(Campaign.Current.MapEventManager.MapEvents);
        var endedMapEvents = GetLinkedParties()
            .GroupBy(party => party.MapEventSide.MapEvent)
            .Where(group => group.Key.IsFinalized || !liveMapEvents.Contains(group.Key))
            .ToArray();

        foreach (var group in endedMapEvents)
        {
            var mapEvent = group.Key;
            var linkedParties = group.ToArray();
            try
            {
                // First, because the settlement a v1.4.8 save kept on MapEvent must be refilled before ResetVillageState
                // reads it. It also has to come before the WaitingRemoval below, since vanilla only derives the settlement
                // while the event isn't finalized.
                RestoreUnsavedStateIfUnlisted(mapEvent);

                // The battle already ended, so mark it finalized before detaching. Removing the last
                // party then cannot run FinalizeEvent again and replay its results.
                if (!mapEvent.IsFinalized)
                {
                    logger.Warning(
                        "Map event {MapEventId} is linked to {PartyCount} parties but is neither listed by the map event manager nor finalized, ending it",
                        mapEvent.StringId,
                        linkedParties.Length);
                    ResetVillageState(mapEvent);
                    mapEvent.State = MapEventState.WaitingRemoval;
                }

                releasedParties.AddRange(ReleaseLinkedParties(mapEvent, linkedParties));
            }
            catch (Exception e)
            {
                logger.Error(e, "Failed to release the parties of ended map event {MapEventId}", mapEvent.StringId);
                failedMapEventIds.Add(mapEvent.StringId);
            }
        }

        return (releasedParties.ToArray(), failedMapEventIds.ToArray());
    }

    // FinalizeEventAux sets WaitingRemoval before its listeners, the component's OnFinalize and the party
    // detach, so none of those ran. Redo the village state and the detach, without replaying results.
    public void ReleaseFailedFinalization(MapEvent mapEvent)
    {
        ResetVillageState(mapEvent);

        var linkedParties = GetLinkedParties()
            .Where(party => ReferenceEquals(party.MapEventSide.MapEvent, mapEvent))
            .ToArray();
        ReleaseLinkedParties(mapEvent, linkedParties);
    }

    private static PartyBase[] GetLinkedParties() =>
        Campaign.Current.CampaignObjectManager.MobileParties
            .Where(mobileParty => mobileParty != null)
            .Select(mobileParty => mobileParty.Party)
            .Concat(Settlement.All
                .Where(settlement => settlement != null)
                .Select(settlement => settlement.Party))
            .Where(party => party?.MapEventSide?.MapEvent != null)
            .ToArray();

    private PartyBase[] ReleaseLinkedParties(MapEvent mapEvent, IReadOnlyList<PartyBase> linkedParties)
    {
        var candidates = CollectReleaseCandidates(mapEvent, linkedParties);
        var componentName = mapEvent.Component?.GetType().Name;
        var battleState = mapEvent.BattleState;

        var (repairedLinks, removedEntries) = RepairPartySideLinks(mapEvent);
        ClearLinksWithoutEntry(mapEvent, candidates);
        DetachFromFinalizedEvent(mapEvent);

        foreach (var party in candidates)
        {
            // A link the event's sides never listed has no membership left to remove.
            if (ReferenceEquals(party.MapEventSide?.MapEvent, mapEvent))
                party._mapEventSide = null;
        }

        // A party that now belongs to another live event was not released from this one.
        var released = candidates.Where(party => party.MapEventSide == null).ToArray();

        logger.Warning(
            "Released {PartyCount} parties from ended map event {MapEventId} ({Component}, {BattleState}, repaired {RepairedLinkCount} links, removed {RemovedEntryCount} entries): {PartyIds}",
            released.Length,
            mapEvent.StringId,
            componentName,
            battleState,
            repairedLinks,
            removedEntries,
            string.Join(", ", released.Select(party => party.Id)));

        foreach (var party in released)
        {
            // A party its side didn't list left without the normal removal, which gives the health back after practice.
            if (practiceBattleRegistry.IsPractice(mapEvent))
                practiceBattleHealth.GiveBack(party);

            var mobileParty = party.MobileParty;
            if (mobileParty != null && mobileParty.IsActive && !mobileParty.IsPlayerParty())
                mobileParty.ResetNavigationToHold();
        }

        return released;
    }

    // Releasing an army leader also releases its attached parties, and vanilla removal of a linked
    // party that has no entry in its side reads index -1.
    private static void ClearLinksWithoutEntry(MapEvent mapEvent, IEnumerable<PartyBase> parties)
    {
        foreach (var party in parties)
        {
            var side = party._mapEventSide;
            if (side == null || !ReferenceEquals(side._mapEvent, mapEvent))
                continue;

            if (!side._battleParties.Any(entry => ReferenceEquals(entry?.Party, party)))
                party._mapEventSide = null;
        }
    }

    // WaitingRemoval skips the component's OnBeforeFinalize and OnFinalize, the only calls that move
    // the village off the state its OnInitialize set (raid in OnBeforeFinalize, force supplies and
    // force volunteers in OnFinalize). Apply only that village state change, not the completed events.
    private static void ResetVillageState(MapEvent mapEvent)
    {
        var settlement = mapEvent.MapEventSettlement;
        var villageState = settlement?.Village?.VillageState;

        if (mapEvent.IsRaid && villageState == Village.VillageStates.BeingRaided)
        {
            if (settlement.SettlementHitPoints <= 1E-05f)
                ChangeVillageStateAction.ApplyBySettingToLooted(settlement, mapEvent.AttackerSide?.LeaderParty?.MobileParty);
            else
                ChangeVillageStateAction.ApplyBySettingToNormal(settlement);
        }
        else if ((mapEvent.IsForcingSupplies && villageState == Village.VillageStates.ForcedForSupplies) ||
            (mapEvent.IsForcingVolunteers && villageState == Village.VillageStates.ForcedForVolunteers))
        {
            ChangeVillageStateAction.ApplyBySettingToNormal(settlement);
        }
    }

    // Gives an unlisted event the unsaved state the load restores only for listed ones: the component's back-reference
    // (read on every field battle party add and remove), position lists, tracker and a v1.4.8 save's settlement.
    private void RestoreUnsavedStateIfUnlisted(MapEvent mapEvent)
    {
        if (Campaign.Current.MapEventManager.MapEvents.Contains(mapEvent))
            return;

        if (TrackerField(mapEvent) == null)
            TrackerField(mapEvent) = new TroopUpgradeTracker();

        var component = mapEvent.Component;
        if (component == null)
            return;

        // The steps of the component's AfterLoad, split so only the settlement step is caught.
        component.MapEvent = mapEvent;

        // A settlement that fails to derive, as for a side without a leader party, is only logged.
        // OnAfterLoad still runs, because the detach reads the position lists it builds.
        if (!mapEvent.IsFinalized)
        {
            try
            {
                component.UpdateMapEventSettlement();
            }
            catch (Exception e)
            {
                logger.Warning(e, "Could not derive the settlement of unlisted map event {MapEventId}", mapEvent.StringId);
            }
        }

        component.OnAfterLoad();
    }

    private (int RepairedLinks, int RemovedEntries) RepairPartySideLinks(MapEvent mapEvent)
    {
        var repairedLinks = 0;
        var removedEntries = 0;
        var sides = (mapEvent._sides ?? Array.Empty<MapEventSide>())
            .Where(side => side != null)
            .ToArray();
        var memberships = new Dictionary<PartyBase, List<MapEventSide>>();

        foreach (var side in sides)
        {
            foreach (var mapEventParty in side.Parties)
            {
                var party = mapEventParty?.Party;
                if (party == null)
                    continue;

                if (!memberships.TryGetValue(party, out var partySides))
                {
                    partySides = new List<MapEventSide>();
                    memberships.Add(party, partySides);
                }

                if (!partySides.Contains(side))
                    partySides.Add(side);
            }
        }

        var canonicalSides = new Dictionary<PartyBase, MapEventSide>();
        foreach (var membership in memberships)
        {
            var party = membership.Key;
            var linkedSide = party.MapEventSide;

            if (linkedSide != null && membership.Value.Contains(linkedSide))
            {
                canonicalSides.Add(party, linkedSide);
                continue;
            }

            // A link to another live map event is authoritative. Drop this loaded event's stale
            // membership instead of moving the party out of its current event.
            if (linkedSide != null && !sides.Contains(linkedSide))
                continue;

            canonicalSides.Add(party, membership.Value[0]);
        }

        var retainedParties = new HashSet<PartyBase>();
        foreach (var side in sides)
        {
            for (var i = side._battleParties.Count - 1; i >= 0; i--)
            {
                var party = side._battleParties[i]?.Party;
                if (party != null &&
                    canonicalSides.TryGetValue(party, out var canonicalSide) &&
                    ReferenceEquals(canonicalSide, side) &&
                    retainedParties.Add(party))
                {
                    continue;
                }

                side._battleParties.RemoveAt(i);
                removedEntries++;
            }

            if (side._battleParties.Count > 0 &&
                !side._battleParties.Any(entry => ReferenceEquals(entry?.Party, side.LeaderParty)))
            {
                side.LeaderParty = side._battleParties[0].Party;
                side._mapFaction = side.LeaderParty.MapFaction;
            }
        }

        foreach (var membership in canonicalSides)
        {
            if (ReferenceEquals(membership.Key.MapEventSide, membership.Value))
                continue;

            membership.Key._mapEventSide = membership.Value;
            repairedLinks++;
        }

        return (repairedLinks, removedEntries);
    }

    // Finalizes a loaded player battle, or only detaches its parties when it is already finalized.
    private void FinalizeOrRepairEvent(MapEvent mapEvent)
    {
        if (!mapEvent.IsFinalized)
        {
            logger.Information(
                "Finalizing loaded player map event {MapEventId} with {PartyCount} involved parties",
                mapEvent.StringId,
                mapEvent.InvolvedParties.Count());
            mapEvent.FinalizeEvent();

            // The finalize patches don't announce the end until the server runs, so without this nobody parks the offline players' parties.
            if (practiceBattleRegistry.IsPractice(mapEvent))
                DetachFromFinalizedEvent(mapEvent);
            return;
        }

        logger.Warning(
            "Detaching {PartyCount} parties from half-finalized loaded player map event {MapEventId}",
            mapEvent.InvolvedParties.Count(),
            mapEvent.StringId);
        DetachFromFinalizedEvent(mapEvent);
    }

    // Empties the sides of an event that is already finalized and retires its network object,
    // without running FinalizeEvent (and its battle results) again.
    private void DetachFromFinalizedEvent(MapEvent mapEvent)
    {
        mapEvent.AttackerSide?.HandleMapEventEnd();
        mapEvent.DefenderSide?.HandleMapEventEnd();
        messageBroker.Publish(mapEvent, new MapEventFinalized(mapEvent));

        if (objectManager.Contains(mapEvent))
            messageBroker.Publish(mapEvent, new InstanceDestroyed<MapEvent>(mapEvent));
    }

    private MapEvent[] GetLoadedPlayerMapEvents()
    {
        var mapEvents = Campaign.Current.MapEventManager.MapEvents
            .Where(mapEvent => !mapEvent.IsFinalized && mapEvent.ContainsPlayerParty())
            .ToList();

        foreach (var player in playerManager.Players)
        {
            if (!TryGetSavedPlayerParty(player.MobilePartyId, out var party))
                continue;

            var mapEvent = party.MapEvent;
            if (mapEvent == null ||
                mapEvents.Any(candidate => ReferenceEquals(candidate, mapEvent)))
            {
                continue;
            }

            mapEvents.Add(mapEvent);
        }

        return mapEvents.ToArray();
    }

    private bool TryGetSavedPlayerParty(string partyId, out MobileParty party)
    {
        if (objectManager.TryGetObject(partyId, out party))
            return true;

        var partyStringId = global::GameInterface.Services.ObjectManager.ObjectManager.Compact(
            partyId,
            typeof(MobileParty));
        party = string.IsNullOrEmpty(partyStringId)
            ? null
            : Campaign.Current.CampaignObjectManager.MobileParties
                .FirstOrDefault(candidate => candidate.StringId == partyStringId);
        if (party == null)
            return objectManager.TryGetObjectWithLogging(partyId, out party);

        logger.Warning(
            "Resolved saved player party {PartyId} from CampaignObjectManager because it was missing from the network object manager",
            partyId);
        return true;
    }
}
