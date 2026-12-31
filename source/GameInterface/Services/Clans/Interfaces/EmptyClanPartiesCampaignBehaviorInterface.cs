using Common.Logging;
using Coop.Api.Messaging;
using GameInterface.Services.Clans.Extensions;
using GameInterface.Services.Clans.Messages;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.UI.Notifications.Messages;
using Helpers;
using Serilog;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Naval;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.LinQuick;
using EmptyClanParty = TaleWorlds.CampaignSystem.CampaignBehaviors.EmptyClanPartiesCampaignBehavior.EmptyClanParty;

namespace GameInterface.Services.Clans.Interfaces;

public interface IEmptyClanPartiesCampaignBehaviorInterface : IGameAbstraction
{
    void OnMobilePartyDestroyed(MobileParty party, PartyBase destroyerParty);
    void OnBeforeHeroKilled(Hero victim);
    void OnMobilePartyCreated(MobileParty party);
    void OnHeroJoinedParty(Hero hero, MobileParty party);
    void TryCreateNewClanMobilePartyFromCachedEmptyParties(Hero hero, Settlement settlement);
    void TransferCachedLordPartyToNewParty(Hero cachedPartyLeader, PartyBase newParty);
    void DisbandCachedLordParty(Hero cachedPartyLeader);
    void DisbandRejoinedCachedLordParties();
    bool HasEmptyClanParty(Hero leader);
    void AddEmptyClanParty(Hero leader, IEnumerable<Ship> ships);
    bool TryTakeEmptyClanParty(Hero leader, out EmptyClanParty emptyClanParty);
}

public class EmptyClanPartiesCampaignBehaviorInterface : IEmptyClanPartiesCampaignBehaviorInterface
{
    private static readonly ILogger Logger = LogManager.GetLogger<EmptyClanPartiesCampaignBehaviorInterface>();

    private readonly IMessageBroker messageBroker;

    public EmptyClanPartiesCampaignBehaviorInterface(IMessageBroker messageBroker)
    {
        this.messageBroker = messageBroker;
    }

    private static List<EmptyClanParty> EmptyClanParties =>
        Campaign.Current.GetCampaignBehavior<EmptyClanPartiesCampaignBehavior>()._emptyClanParties;

    public void OnMobilePartyDestroyed(MobileParty party, PartyBase destroyerParty)
    {
        Hero owner = party.Owner;
        if (owner == null || !owner.Clan.IsPlayerClan() || owner.IsPlayerHero() || owner.IsDead || party.IsCaravan || party.IsDisbanding || destroyerParty == null) return;

        var ships = new List<Ship>();
        if (!party.IsCurrentlyAtSea)
        {
            // Clearing Owner removes the ship from party.Ships, so walk it backwards
            for (int i = party.Ships.Count - 1; i >= 0; i--)
            {
                Ship ship = party.Ships[i];
                ship.Owner = null;
                ships.Add(ship);
            }
        }

        AddEmptyClanParty(owner, ships);
        messageBroker.Publish(this, new EmptyClanPartyAdded(owner, ships.ToArray()));
    }

    public void OnBeforeHeroKilled(Hero victim)
    {
        if (!victim.Clan.IsPlayerClan() || victim.IsPlayerHero()) return;

        DisbandCachedLordParty(victim);
    }

    public void OnMobilePartyCreated(MobileParty party)
    {
        if (!party.ActualClan.IsPlayerClan() || party.LeaderHero == null || party.IsCaravan || party.IsPlayerParty()) return;

        TransferCachedLordPartyToNewParty(party.LeaderHero, party.Party);
    }

    public void OnHeroJoinedParty(Hero hero, MobileParty party)
    {
        if (!hero.Clan.IsPlayerClan() || !party.IsPlayerParty()) return;

        DisbandCachedLordParty(hero);
    }

    public void TryCreateNewClanMobilePartyFromCachedEmptyParties(Hero hero, Settlement settlement)
    {
        if (hero == null || !hero.IsActive || !hero.Clan.IsPlayerClan() || hero.IsPlayerHero() || hero.PartyBelongedTo != null) return;
        if (!TryTakeEmptyClanParty(hero, out var emptyClanParty)) return;

        messageBroker.Publish(this, new EmptyClanPartyRemoved(hero));
        MobileParty mobileParty = MobilePartyHelper.SpawnLordParty(hero, settlement);
        foreach (Ship ship in emptyClanParty.Ships)
        {
            ChangeShipOwnerAction.ApplyByTransferring(mobileParty.Party, ship);
        }
    }

    public void TransferCachedLordPartyToNewParty(Hero cachedPartyLeader, PartyBase newParty)
    {
        if (!TryTakeEmptyClanParty(cachedPartyLeader, out var emptyClanParty)) return;

        messageBroker.Publish(this, new EmptyClanPartyRemoved(cachedPartyLeader));
        foreach (Ship ship in emptyClanParty.Ships)
        {
            ChangeShipOwnerAction.ApplyByTransferring(newParty, ship);
        }
    }

    public void DisbandCachedLordParty(Hero cachedPartyLeader)
    {
        if (!TryTakeEmptyClanParty(cachedPartyLeader, out var emptyClanParty)) return;

        messageBroker.Publish(this, new EmptyClanPartyRemoved(cachedPartyLeader));
        DistributePartyShipsAndRecoverGold(emptyClanParty);
    }

    public void DisbandRejoinedCachedLordParties()
    {
        // Disbanding removes the entry from the list
        foreach (var emptyClanParty in EmptyClanParties.ToArray())
        {
            Hero leader = emptyClanParty.Leader;
            if (!leader.IsActive || leader.PartyBelongedTo == null) continue;

            try
            {
                OnHeroJoinedParty(leader, leader.PartyBelongedTo);
            }
            catch (Exception e)
            {
                Logger.Error(e, "Failed to disband the empty clan party of {HeroId}", leader.StringId);
            }
        }
    }

    public bool HasEmptyClanParty(Hero leader) => EmptyClanParties.Exists(x => x.Leader == leader);

    public void AddEmptyClanParty(Hero leader, IEnumerable<Ship> ships)
    {
        var emptyClanParty = new EmptyClanParty(leader);
        emptyClanParty.Ships.AddRange(ships);
        EmptyClanParties.Add(emptyClanParty);
    }

    public bool TryTakeEmptyClanParty(Hero leader, out EmptyClanParty emptyClanParty)
    {
        var emptyClanParties = EmptyClanParties;
        int index = emptyClanParties.FindIndex(x => x.Leader == leader);
        if (index < 0)
        {
            emptyClanParty = default;
            return false;
        }

        emptyClanParty = emptyClanParties[index];
        emptyClanParties.RemoveAt(index);
        return true;
    }

    private void DistributePartyShipsAndRecoverGold(EmptyClanParty emptyClanParty)
    {
        Clan clan = emptyClanParty.Leader.Clan;
        List<Ship> ships = emptyClanParty.Ships;
        for (int i = ships.Count - 1; i >= 0; i--)
        {
            MobileParty receiver = ShipHelper.GetClanPartyToGetAvailableShip(ships[i], clan, out bool doesPartyNeedShips);
            if (receiver == null || !doesPartyNeedShips) continue;

            ChangeShipOwnerAction.ApplyByTransferring(receiver.Party, ships[i]);
            ships.RemoveAt(i);
        }

        if (ships.Count == 0) return;

        // ShipHelper only applies the selling penalty for Clan.PlayerClan, which is never a player's clan on the server
        var shipCostModel = Campaign.Current.Models.ShipCostModel;
        PartyBase seller = clan.Leader.PartyBelongedTo?.Party;
        int gold = (int)ships.SumQ(ship => shipCostModel.GetShipTradeValue(ship, seller, null));
        gold = (int)(gold * shipCostModel.GetShipSellingPenalty());

        GiveGoldAction.ApplyBetweenCharacters(null, clan.Leader, gold);
        messageBroker.Publish(this, new NotifyEmptyClanPartyShipsRecovered(clan.Leader, emptyClanParty.Leader, gold));
    }
}
