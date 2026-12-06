using Common;
using Common.Logging;
using Common.Messaging;
using Common.Network;
using Common.Util;
using GameInterface.Services.Armies.Messages;
using GameInterface.Services.Armies.Patches;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using Serilog;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Map;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;

namespace GameInterface.Services.Armies.Handlers;

/// <summary>
/// Handler for <see cref="Army"/> messages
/// </summary>
public class ArmyHandler : IHandler
{

    private static readonly ILogger Logger = LogManager.GetLogger<ArmyHandler>();
    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IObjectManager objectManager;
    private readonly IPlayerManager playerManager;

    public ArmyHandler(IMessageBroker messageBroker, INetwork network, IObjectManager objectManager, IPlayerManager playerManager)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.objectManager = objectManager;
        this.playerManager = playerManager;

        messageBroker.Subscribe<MobilePartyInArmyAdded>(HandleAddMobilePartyInArmy);
        messageBroker.Subscribe<NetworkAddMobilePartyInArmy>(HandleChangeAddMobilePartyInArmy);
        messageBroker.Subscribe<MobilePartyInArmyRemoved>(HandleRemoveMobilePartyInArmy);
        messageBroker.Subscribe<NetworkRemovePartyInArmy>(HandleChangeRemoveMobilePartyInArmy);
        messageBroker.Subscribe<AbandonArmy>(HandleAbandonArmy);
        messageBroker.Subscribe<NetworkAbandonArmy>(HandleNetworkAbandonArmy);
        messageBroker.Subscribe<ArmyAiBehaviorObjectChanged>(HandleArmyAiBehaviorObjectChanged);
        messageBroker.Subscribe<NetworkSetArmyAiBehaviorObject>(HandleNetworkSetArmyAiBehaviorObject);
        messageBroker.Subscribe<PlayerCreatedArmy>(HandlePlayerCreatedArmy);
        messageBroker.Subscribe<NetworkPlayerCreatedArmy>(HandleNetworkPlayerCreatedArmy);
        messageBroker.Subscribe<PlayerBoostedArmyCohesion>(HandlePlayerBoostedArmyCohesion);
        messageBroker.Subscribe<NetworkPlayerBoostedArmyCohesion>(HandleNetworkPlayerBoostedArmyCohesion);
        messageBroker.Subscribe<ChangeClanInfluence>(HandleInfluencespent);
        messageBroker.Subscribe<NetworkChangeClanInfluence>(HandleNetworkInfluencespent);
        messageBroker.Subscribe<SetArmyKingdom>(HandleSetArmyKingdom);
        messageBroker.Subscribe<NetworkSetArmyKingdom>(HandleNetworkSetArmyKingdom);
        messageBroker.Subscribe<ArmyFullyCreated>(HandleArmyFullyCreated);
        messageBroker.Subscribe<NetworkArmyFullyCreated>(HandleNetworkArmyFullyCreated);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<MobilePartyInArmyAdded>(HandleAddMobilePartyInArmy);
        messageBroker.Unsubscribe<NetworkAddMobilePartyInArmy>(HandleChangeAddMobilePartyInArmy);
        messageBroker.Unsubscribe<MobilePartyInArmyRemoved>(HandleRemoveMobilePartyInArmy);
        messageBroker.Unsubscribe<NetworkRemovePartyInArmy>(HandleChangeRemoveMobilePartyInArmy);
        messageBroker.Unsubscribe<AbandonArmy>(HandleAbandonArmy);
        messageBroker.Unsubscribe<NetworkAbandonArmy>(HandleNetworkAbandonArmy);
        messageBroker.Unsubscribe<ArmyAiBehaviorObjectChanged>(HandleArmyAiBehaviorObjectChanged);
        messageBroker.Unsubscribe<NetworkSetArmyAiBehaviorObject>(HandleNetworkSetArmyAiBehaviorObject);
        messageBroker.Unsubscribe<PlayerCreatedArmy>(HandlePlayerCreatedArmy);
        messageBroker.Unsubscribe<NetworkPlayerCreatedArmy>(HandleNetworkPlayerCreatedArmy);
        messageBroker.Unsubscribe<PlayerBoostedArmyCohesion>(HandlePlayerBoostedArmyCohesion);
        messageBroker.Unsubscribe<NetworkPlayerBoostedArmyCohesion>(HandleNetworkPlayerBoostedArmyCohesion);
        messageBroker.Unsubscribe<ChangeClanInfluence>(HandleInfluencespent);
        messageBroker.Unsubscribe<NetworkChangeClanInfluence>(HandleNetworkInfluencespent);
        messageBroker.Unsubscribe<SetArmyKingdom>(HandleSetArmyKingdom);
        messageBroker.Unsubscribe<NetworkSetArmyKingdom>(HandleNetworkSetArmyKingdom);
        messageBroker.Unsubscribe<ArmyFullyCreated>(HandleArmyFullyCreated);
        messageBroker.Unsubscribe<NetworkArmyFullyCreated>(HandleNetworkArmyFullyCreated);
    }

    private void HandleAddMobilePartyInArmy(MessagePayload<MobilePartyInArmyAdded> obj)
    {
        if (!objectManager.TryGetIdWithLogging(obj.What.Army, out var armyId)) return;

        if (!objectManager.TryGetIdWithLogging(obj.What.MobileParty, out var mobilePartyId)) return;

        var message = new NetworkAddMobilePartyInArmy(armyId, mobilePartyId, obj.What.AddPartyToMergedPartiesBool);

        // Broadcast to all the clients that the state was changed   
        network.SendAll(message);
    }

    private void HandleChangeAddMobilePartyInArmy(MessagePayload<NetworkAddMobilePartyInArmy> payload)
    {
        var obj = payload.What;
        GameThread.RunSafe(() =>
        {
            if (objectManager.TryGetObjectWithLogging(obj.MobilePartyId, out MobileParty mobileParty) == false) return;
            if (objectManager.TryGetObjectWithLogging<Army>(obj.ArmyId, out var army) == false) return;

            // Sent before the add because the add fires the joined army notification, and clients
            // need the party in the army when it arrives
            if (ModInformation.IsServer)
            {
                network.SendAll(new NetworkAddMobilePartyInArmy(obj.ArmyId, obj.MobilePartyId, obj.AddPartyToMergedPartiesBool));
            }

            ArmyPatches.AddMobilePartyInArmy(mobileParty, army);

            if (obj.AddPartyToMergedPartiesBool && mobileParty.AttachedTo != army.LeaderParty) 
            {
                using (new AllowedThread())
                {
                    army.AddPartyToMergedParties(mobileParty);
                }
            }
        });
    }

    private void HandleRemoveMobilePartyInArmy(MessagePayload<MobilePartyInArmyRemoved> obj)
    {
        if (!objectManager.TryGetIdWithLogging(obj.What.Army, out var armyId)) return;
        if (!objectManager.TryGetIdWithLogging(obj.What.MobileParty, out var mobilePartyId)) return;
        var clientMobilePartyId = string.Empty;
        if (obj.What.ClientMobileParty != null)
        {
            if (!objectManager.TryGetIdWithLogging(obj.What.ClientMobileParty, out clientMobilePartyId)) return;
        }

        var message = new NetworkRemovePartyInArmy(armyId, mobilePartyId, clientMobilePartyId);
        // Broadcast to all the clients that the state was changed
        network.SendAll(message);
    }

    private void HandleChangeRemoveMobilePartyInArmy(MessagePayload<NetworkRemovePartyInArmy> payload)
    {
        var data = payload.What;
        GameThread.RunSafe(() =>
        {
            if (objectManager.TryGetObjectWithLogging(data.MobilePartyId, out MobileParty mobileParty) == false) return;
            if (objectManager.TryGetObjectWithLogging<Army>(data.ArmyId, out var army) == false) return;
            MobileParty clientMobileParty = null;
            if (!string.IsNullOrEmpty(data.ClientMobilePartyId))
            {
                objectManager.TryGetObjectWithLogging(data.ClientMobilePartyId, out clientMobileParty);
            }
            
            // Keep the receive allowance on the thread that performs the mutation.
            using (ModInformation.IsClient ? new AllowedThread() : null)
            {
                ArmyPatches.RemoveMobilePartyInArmyImmediate(mobileParty, army, clientMobileParty);
            }
            if (ModInformation.IsServer)
            {
                network.SendAll(new NetworkRemovePartyInArmy(data.ArmyId, data.MobilePartyId, data.ClientMobilePartyId));
            }
        });
    }

    private void HandleAbandonArmy(MessagePayload<AbandonArmy> obj)
    {
        if (!objectManager.TryGetIdWithLogging(obj.What.Army, out var armyId)) return;
        if (!objectManager.TryGetIdWithLogging(obj.What.MobileParty, out var mobilePartyId)) return;
        var clientMobilePartyId = string.Empty;
        if (obj.What.ClientMobileParty != null)
        {
            if (!objectManager.TryGetIdWithLogging(obj.What.ClientMobileParty, out clientMobilePartyId)) return;
        }

        var message = new NetworkAbandonArmy(armyId, mobilePartyId, clientMobilePartyId);
        // Broadcast to the server
        network.SendAll(message);
    }

    private void HandleNetworkAbandonArmy(MessagePayload<NetworkAbandonArmy> payload)
    {
        var data = payload.What;
        GameThread.RunSafe(() =>
        {
            if (objectManager.TryGetObjectWithLogging(data.MobilePartyId, out MobileParty mobileParty) == false) return;
            if (objectManager.TryGetObjectWithLogging<Army>(data.ArmyId, out var army) == false) return;
            MobileParty clientMobileParty = null;
            if (!string.IsNullOrEmpty(data.ClientMobilePartyId))
            {
                objectManager.TryGetObjectWithLogging(data.ClientMobilePartyId, out clientMobileParty);
            }
            //The only publishers that set abandonArmy: true are client menu prefixes,
            // so there is no need for ChargeAbandonCost in HandleRemoveMobilePartyInArmy
            var hero = mobileParty.LeaderHero;
            if (hero != null
                && objectManager.TryGetIdWithLogging(hero, out var heroId)
                && playerManager.IsSenderControllingHero(payload.Who, heroId))
            {
                ChargeAbandonCost(mobileParty, army);
            }
            else
            {
                Logger.Warning("Abandon charge skipped for {PartyId}, sender does not control its leader", data.MobilePartyId);
            }
            ArmyPatches.RemoveMobilePartyInArmyImmediate(mobileParty, army, clientMobileParty);

            if (ModInformation.IsServer)
            {
                network.SendAll(new NetworkRemovePartyInArmy(data.ArmyId, data.MobilePartyId, data.ClientMobilePartyId));
            }
        });
    }

    private static void ChargeAbandonCost(MobileParty party, Army army)
    {
        // duplicate or late abandon for a party that already left must not bill again
        if (party.Army != army) return;

        var clan = party.LeaderHero?.Clan;
        if (clan == null) return;

        var cost = (float)Campaign.Current.Models.DiplomacyModel.GetInfluenceCostOfAbandoningArmy();
        ChangeClanInfluenceAction.Apply(clan, -cost);
    }

    private void HandleArmyAiBehaviorObjectChanged(MessagePayload<ArmyAiBehaviorObjectChanged> payload)
    {
        var obj = payload.What;
        if (!objectManager.TryGetIdWithLogging(obj.Army, out var armyId)) return;

        bool isSettlement = obj.AiBehaviorObject is Settlement;
        string objectId = null;
        if (obj.AiBehaviorObject != null &&
            !objectManager.TryGetIdWithLogging(obj.AiBehaviorObject, out objectId)) return;

        var message = new NetworkSetArmyAiBehaviorObject(armyId, objectId, isSettlement);

        // Broadcast to all the clients that the state was changed   
        network.SendAll(message);
    }

    private void HandleNetworkSetArmyAiBehaviorObject(MessagePayload<NetworkSetArmyAiBehaviorObject> payload)
    {
        var obj = payload.What;
        GameThread.RunSafe(() =>
        {
            if (objectManager.TryGetObjectWithLogging<Army>(obj.ArmyId, out var army) == false) return;

            IMapPoint mapPoint;
            if (obj.AiBehaviorObjectId == null)
            {
                ArmyPatches.SetAiBehaviorObject(army, null);
                return;
            }

            if (obj.IsSettlement)
            {
                if (!objectManager.TryGetObjectWithLogging<Settlement>(obj.AiBehaviorObjectId, out var settlement)) return;
                mapPoint = settlement;
            }
            else
            {
                if (!objectManager.TryGetObjectWithLogging<MobileParty>(obj.AiBehaviorObjectId, out var party)) return;
                mapPoint = party;
            }

            ArmyPatches.SetAiBehaviorObject(army, mapPoint);
        });
    }
    private void HandlePlayerCreatedArmy(MessagePayload<PlayerCreatedArmy> payload)
    {
        var obj = payload.What;
        if (!objectManager.TryGetIdWithLogging(obj.Kingdom, out var kingdomId)) return;
        if (!objectManager.TryGetIdWithLogging(obj.Leader, out var leaderId)) return;
        if (!objectManager.TryGetIdWithLogging(obj.TargetSettlement, out var targetSettlementId)) return;
        var partyIds = new List<string>();
        foreach (var party in obj.Parties)
        {
            if (!objectManager.TryGetIdWithLogging(party, out var partyId)) continue;
            partyIds.Add(partyId);
        }

        var message = new NetworkPlayerCreatedArmy(kingdomId, leaderId, targetSettlementId, obj.ArmyType.ToString(), partyIds);
        network.SendAll(message);
    }

    private void HandleNetworkPlayerCreatedArmy(MessagePayload<NetworkPlayerCreatedArmy> payload)
    {
        var obj = payload.What;
        GameThread.RunSafe(() =>
        {
            if (!playerManager.IsSenderControllingHero(payload.Who, obj.LeaderId)) return;
            if (!objectManager.TryGetObjectWithLogging<Kingdom>(obj.KingdomId, out var kingdom)) return;
            if (!objectManager.TryGetObjectWithLogging<Hero>(obj.LeaderId, out var leader)) return;
            if (!objectManager.TryGetObjectWithLogging<Settlement>(obj.TargetSettlementId, out var targetSettlement)) return;
            var parties = new List<MobileParty>();
            foreach (var partyId in obj.PartyIds)
            {
                if (!objectManager.TryGetObjectWithLogging<MobileParty>(partyId, out var party)) continue;
                parties.Add(party);
            }
            var armyType = (Army.ArmyTypes)Enum.Parse(typeof(Army.ArmyTypes), obj.ArmyTypeId);
            kingdom.CreateArmy(leader, targetSettlement, armyType);
            var army = leader.PartyBelongedTo?.Army;
            if (army == null)
            {
                return;
            }
            foreach (var party in parties)
            {
                party.Army = army;
            }
            CampaignEventDispatcher.Instance.OnArmyOverlaySetDirty();
        });
    }
    private void HandlePlayerBoostedArmyCohesion(MessagePayload<PlayerBoostedArmyCohesion> payload)
    {
        var obj = payload.What;
        if (!objectManager.TryGetIdWithLogging(obj.ArmyLeaderParty, out var leaderPartyId)) return;

        network.SendAll(new NetworkPlayerBoostedArmyCohesion(leaderPartyId, obj.CohesionToGain, obj.InfluenceCost));
    }

    private void HandleNetworkPlayerBoostedArmyCohesion(MessagePayload<NetworkPlayerBoostedArmyCohesion> payload)
    {
        var obj = payload.What;
        if (!objectManager.TryGetObjectWithLogging<MobileParty>(obj.ArmyLeaderPartyId, out var leaderParty)) return;

        GameThread.RunSafe(() =>
        {
            if (leaderParty.Army == null) return;
            // BoostCohesionWithInfluence increments Army.Cohesion and deducts influence.
            // Do not deduct influence separately it is fully handled here
            leaderParty.Army.BoostCohesionWithInfluence(obj.CohesionToGain, obj.InfluenceCost);
        });
    }
    private void HandleInfluencespent(MessagePayload<ChangeClanInfluence> payload)
    {
        if (!objectManager.TryGetIdWithLogging(payload.What.PlayerClan, out var playerClanId)) return;
        network.SendAll(new NetworkChangeClanInfluence(playerClanId, payload.What.Influence));
    }
    private void HandleNetworkInfluencespent(MessagePayload<NetworkChangeClanInfluence> payload)
    {
        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObjectWithLogging<Clan>(payload.What.PlayerClanId, out var playerClan)) return;
            ChangeClanInfluenceAction.Apply(playerClan, (float)(-(float)(payload.What.Influence)));
        });
    }
    private void HandleSetArmyKingdom(MessagePayload<SetArmyKingdom> payload)
    {
        if (!objectManager.TryGetIdWithLogging(payload.What.Army, out var armyId)) return;
        var kingdomId = string.Empty;
        if (payload.What.Kingdom != null)
        {
            if (!objectManager.TryGetIdWithLogging(payload.What.Kingdom, out  kingdomId)) return;
        }
        network.SendAll(new NetworkSetArmyKingdom(armyId, kingdomId));
    }
    private void HandleNetworkSetArmyKingdom(MessagePayload<NetworkSetArmyKingdom> payload)
    {
        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObjectWithLogging<Army>(payload.What.ArmyId, out var army)) return;
            Kingdom kingdom = null;
            if (!string.IsNullOrEmpty(payload.What.KingdomId))
            {
                if (!objectManager.TryGetObjectWithLogging<Kingdom>(payload.What.KingdomId, out kingdom)) return;
            }
            using (new AllowedThread())
            {
                army.Kingdom = kingdom;
            }
        });
    }

    private void HandleArmyFullyCreated(MessagePayload<ArmyFullyCreated> payload)
    {
        var obj = payload.What;

        if (!objectManager.TryGetIdWithLogging(obj.Army, out var armyId)) return;

        network.SendAll(new NetworkArmyFullyCreated(armyId));
    }

    private void HandleNetworkArmyFullyCreated(MessagePayload<NetworkArmyFullyCreated> payload)
    {
        var obj = payload.What;

        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObject<Army>(obj.ArmyId, out var army)) return;

            CampaignEventDispatcher.Instance.OnArmyCreated(army);
        });
    }
}