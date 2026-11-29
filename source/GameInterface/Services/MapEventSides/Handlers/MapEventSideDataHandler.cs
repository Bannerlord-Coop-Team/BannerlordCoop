using Common;
using Common.Logging;
using Common.Messaging;
using Common.Network;
using Common.Util;
using GameInterface.Services.MapEventSides.Messages;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.MapEvents.Initialization;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.ObjectManager;
using Serilog;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;

namespace GameInterface.Services.MapEventSides.Handlers;
internal class MapEventSideDataHandler : IHandler
{
    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IObjectManager objectManager;
    private readonly IMapEventInitializationBarrier initializationBarrier;
    private readonly IEncounterMenuConditionRefresher encounterMenuConditionRefresher;
    private readonly IBattleJoinRequestTracker joinRequests;

    private static readonly ILogger Logger = LogManager.GetLogger<MapEventSideDataHandler>();

    public MapEventSideDataHandler(
        IMessageBroker messageBroker,
        INetwork network,
        IObjectManager objectManager,
        IMapEventInitializationBarrier initializationBarrier,
        IEncounterMenuConditionRefresher encounterMenuConditionRefresher,
        IBattleJoinRequestTracker joinRequests)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.objectManager = objectManager;
        this.initializationBarrier = initializationBarrier;
        this.encounterMenuConditionRefresher = encounterMenuConditionRefresher;
        this.joinRequests = joinRequests;

        messageBroker.Subscribe<MapEventPartyRemoved>(Handle);
        messageBroker.Subscribe<NetworkRemoveMapEventParty>(Handle);

        messageBroker.Subscribe<MapEventSideAssigned>(Handle_MapEventSideAssigned);
        messageBroker.Subscribe<NetworkAssignMapEventSide>(Handle_NetworkAssignMapEventSide);

        messageBroker.Subscribe<MapEventPartyBattlePartyAdded>(Handle_MapEventPartyBattlePartyAdded);
        messageBroker.Subscribe<NetworkAddBattleParty>(Handle_NetworkAddBattleParty);

    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<MapEventPartyRemoved>(Handle);
        messageBroker.Unsubscribe<NetworkRemoveMapEventParty>(Handle);
        messageBroker.Unsubscribe<MapEventSideAssigned>(Handle_MapEventSideAssigned);
        messageBroker.Unsubscribe<NetworkAssignMapEventSide>(Handle_NetworkAssignMapEventSide);
        messageBroker.Unsubscribe<MapEventPartyBattlePartyAdded>(Handle_MapEventPartyBattlePartyAdded);
        messageBroker.Unsubscribe<NetworkAddBattleParty>(Handle_NetworkAddBattleParty);
    }

    private void Handle(MessagePayload<MapEventPartyRemoved> payload)
    {
        var data = payload.What;

        if (objectManager.TryGetId(data.MapEventSide, out string sideId) == false) return;
        if (objectManager.TryGetId(data.MapEventParty, out string partyId) == false) return;

        network.SendAll(new NetworkRemoveMapEventParty(sideId, partyId));
    }

    private void Handle(MessagePayload<NetworkRemoveMapEventParty> payload)
    {
        var data = payload.What;

        GameThread.RunSafe(() =>
        {
            try
            {
                if (objectManager.TryGetObject<MapEventParty>(data.PartyId, out var party) == false)
                {
                    Logger.Error("Unable to find {type} with id: {id}", typeof(MapEventParty), data.PartyId);
                    return;
                }
                if (objectManager.TryGetObject<MapEventSide>(data.SideId, out var side) == false)
                {
                    Logger.Error("Unable to find {type} with id: {id}", typeof(MapEventSide), data.SideId);
                    return;
                }

                using (new AllowedThread())
                {
                    // Army attachment replay can have added a local entry for the same party.
                    side._battleParties.RemoveAll(entry =>
                        entry == party || (party.Party != null && entry.Party == party.Party));
                    if (party.Party?.MobileParty != null)
                        side._nearbyPartiesAddedToPlayerMapEvent.Remove(party.Party.MobileParty);
                    if (party.Party?.MapEventSide == side) party.Party._mapEventSide = null;
                }
                encounterMenuConditionRefresher.RefreshForMapEvent(side.MapEvent);
            }
            catch (Exception e)
            {
                Logger.Error(e, "Failed to apply NetworkRemoveMapEventParty");
            }
        });
    }

    private void Handle_MapEventSideAssigned(MessagePayload<MapEventSideAssigned> payload)
    {
        if (!objectManager.TryGetIdWithLogging(payload.What.MapEvent, out var mapEventId)) return;
        if (!objectManager.TryGetIdWithLogging(payload.What.MapEventSide, out var mapEventSideId)) return;

        var message = new NetworkAssignMapEventSide(mapEventId, mapEventSideId, payload.What.Side);
        network.SendAll(message);
    }

    private void Handle_NetworkAssignMapEventSide(MessagePayload<NetworkAssignMapEventSide> payload)
    {
        var data = payload.What;

        var side = (int)data.Side;

        GameThread.RunSafe(() =>
        {
            try
            {
                if (!objectManager.TryGetObjectWithLogging<MapEvent>(data.MapEventId, out var mapEvent)) return;
                if (!objectManager.TryGetObjectWithLogging<MapEventSide>(data.MapEventSideId, out var mapEventSide)) return;

                using (new AllowedThread())
                {
                    mapEvent._sides[side] = mapEventSide;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e, "Failed to apply NetworkAssignMapEventSide");
            }
        });
    }

    private void Handle_MapEventPartyBattlePartyAdded(MessagePayload<MapEventPartyBattlePartyAdded> payload)
    {
        var data = payload.What;
        var party = data.MapEventParty.Party;
        if (!objectManager.TryGetIdWithLogging(data.MapEventParty, out var mapEventPartyId))
            return;
        if (!objectManager.TryGetIdWithLogging(data.MapEventSide, out var mapEventSideId))
            return;
        if (!objectManager.TryGetIdWithLogging(party, out var partyId))
            return;

        var requestId = BattleJoinAttachment.GetRequestId(data.MapEventSide.MapEvent, party);
        var message = new NetworkAddBattleParty(mapEventSideId, mapEventPartyId, partyId, requestId);
        network.SendAll(message);
    }

    private void Handle_NetworkAddBattleParty(MessagePayload<NetworkAddBattleParty> payload)
    {
        if (ModInformation.IsServer)
            return;

        var data = payload.What;

        GameThread.RunSafe(() =>
        {
            try
            {
                if (!objectManager.TryGetObjectWithLogging<MapEventSide>(data.MapEventSideId, out var mapEventSide))
                    return;
                if (!objectManager.TryGetObjectWithLogging<MapEventParty>(data.MapEventPartyId, out var mapEventParty))
                    return;
                if (!objectManager.TryGetObjectWithLogging<PartyBase>(data.PartyId, out var party))
                    return;

                using (new AllowedThread()) mapEventParty.Party = party;
                initializationBarrier.AttachClient(
                    mapEventSide,
                    mapEventParty,
                    () => AfterClientPartyAttached(mapEventSide.MapEvent, party, data));
            }
            catch (Exception e)
            {
                Logger.Error(e, "Failed to apply NetworkAddBattleParty");
            }
        });
    }

    private void AfterClientPartyAttached(MapEvent mapEvent, PartyBase party, NetworkAddBattleParty data)
    {
        if (ModInformation.IsServer) return;

        if (party == PartyBase.MainParty &&
            joinRequests.TryConsumeRejectedJoin(data.JoinRequestId, party, mapEvent, out var originalEncounter))
        {
            if (!ReferenceEquals(PlayerEncounter.Current, originalEncounter) ||
                !ReferenceEquals(originalEncounter.GetEncounteredBattleOrNull(), mapEvent))
            {
                // Leave already closed the original encounter. Remove only this membership and leave the current menu alone.
                bool breakSiege = mapEvent.IsSallyOut && party.Side == BattleSideEnum.Defender;
                network.SendAll(new NetworkRequestLeaveBattle(data.PartyId, finishLocalMenus: false, breakSiege,
                    expectedMapEventPartyId: data.MapEventPartyId));
                return;
            }

            originalEncounter._mapEvent = mapEvent;
            originalEncounter.IsJoinedBattle = true;
            if (Campaign.Current?.CurrentMenuContext?.GameMenu?.StringId == "join_encounter")
                GameMenu.SwitchToMenu("encounter");
        }
        else
        {
            SwitchVillageMenuToEncounterIfNeeded(mapEvent);
        }
        encounterMenuConditionRefresher.RefreshForMapEvent(mapEvent);
    }

    private static void SwitchVillageMenuToEncounterIfNeeded(MapEvent mapEvent)
    {
        if (MobileParty.MainParty.MapEvent != mapEvent)
            return;

        var encounter = PlayerEncounter.Current;
        if (encounter == null)
            return;

        if (encounter.GetBattleOrPlayerMapEvent() != mapEvent)
            return;

        var menuId = Campaign.Current.CurrentMenuContext?.GameMenu.StringId;
        // A defender's add interrupts the looting, so the raider faces it in the encounter menu.
        var raiderWaits = menuId == "raiding_village" && mapEvent.IsRaidHostileAction() && !mapEvent.IsActiveSlowVillageRaid();
        // VillageHostileActionJoinEncounterPatch keeps a village joiner in join_encounter until this add gives it a side.
        // encounter_interrupted runs the same join callbacks, but only StartBattleAction opens it, and StartBattleActionPatches skips that on clients.
        var joinerWaits = menuId == "join_encounter" && mapEvent.IsVillageHostileAction();
        if (raiderWaits || joinerWaits)
            GameMenu.SwitchToMenu("encounter");
    }
}
