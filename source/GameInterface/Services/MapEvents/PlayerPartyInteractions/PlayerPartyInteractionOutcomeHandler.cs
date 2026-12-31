using Common;
using Common.Logging;
using GameInterface.Configuration;
using GameInterface.Services.AnchorPoints.Interfaces;
using GameInterface.Services.BloodFeuds.Interfaces;
using GameInterface.Services.Clans;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Heroes.RomanceFlow;
using GameInterface.Services.Inventory.Data;
using GameInterface.Services.Kingdoms;
using GameInterface.Services.MapEvents.Data;
using GameInterface.Services.MapTracking;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.TroopRosters.Data;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Naval;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;

namespace GameInterface.Services.MapEvents.PlayerPartyInteractions;

internal readonly struct PlayerPartyInteractionOutcome
{
    public readonly string SessionId;
    public readonly string InitiatorPartyId;
    public readonly string ResponderPartyId;
    public readonly PlayerPartyInteractionOutcomeType OutcomeType;
    public readonly ItemRosterElementData[] InitiatorOfferedItems;
    public readonly ItemRosterElementData[] ResponderOfferedItems;
    public readonly int InitiatorOfferedGold;
    public readonly int ResponderOfferedGold;
    public readonly string[] InitiatorOfferedFiefs;
    public readonly string[] ResponderOfferedFiefs;
    public readonly TroopRosterElementData[] InitiatorOfferedPrisoners;
    public readonly TroopRosterElementData[] ResponderOfferedPrisoners;
    public readonly TroopRosterElementData[] InitiatorOfferedTroops;
    public readonly TroopRosterElementData[] ResponderOfferedTroops;
    public readonly bool InitiatorOfferedPeace;
    public readonly bool ResponderOfferedPeace;
    public readonly bool InitiatorOfferedBloodFeudSettlement;
    public readonly bool ResponderOfferedBloodFeudSettlement;
    public readonly PlayerPartyMarriageOfferData[] InitiatorOfferedMarriages;
    public readonly PlayerPartyMarriageOfferData[] ResponderOfferedMarriages;
    public readonly string[] InitiatorOfferedShips;
    public readonly string[] ResponderOfferedShips;
    public readonly PlayerPartyInteractionProposal Proposal;
    public readonly bool IsHostile;
    public readonly string ActorPartyId;
    public readonly Kingdom TargetKingdom;
    public readonly int MercenaryAwardMultiplier;

    public PlayerPartyInteractionOutcome(
        PlayerPartyInteractionSession session,
        PlayerPartyInteractionOutcomeType outcomeType,
        string actorPartyId)
    {
        SessionId = session.SessionId;
        InitiatorPartyId = session.InitiatorPartyId;
        ResponderPartyId = session.ResponderPartyId;
        OutcomeType = outcomeType;
        InitiatorOfferedItems = session.InitiatorOfferedItems ?? Array.Empty<ItemRosterElementData>();
        ResponderOfferedItems = session.ResponderOfferedItems ?? Array.Empty<ItemRosterElementData>();
        InitiatorOfferedGold = session.InitiatorOfferedGold;
        ResponderOfferedGold = session.ResponderOfferedGold;
        InitiatorOfferedFiefs = session.InitiatorOfferedFiefs ?? Array.Empty<string>();
        ResponderOfferedFiefs = session.ResponderOfferedFiefs ?? Array.Empty<string>();
        InitiatorOfferedPrisoners = session.InitiatorOfferedPrisoners ?? Array.Empty<TroopRosterElementData>();
        ResponderOfferedPrisoners = session.ResponderOfferedPrisoners ?? Array.Empty<TroopRosterElementData>();
        InitiatorOfferedTroops = session.InitiatorOfferedTroops ?? Array.Empty<TroopRosterElementData>();
        ResponderOfferedTroops = session.ResponderOfferedTroops ?? Array.Empty<TroopRosterElementData>();
        InitiatorOfferedPeace = session.InitiatorOfferedPeace;
        ResponderOfferedPeace = session.ResponderOfferedPeace;
        InitiatorOfferedBloodFeudSettlement = session.InitiatorOfferedBloodFeudSettlement;
        ResponderOfferedBloodFeudSettlement = session.ResponderOfferedBloodFeudSettlement;
        InitiatorOfferedMarriages = session.InitiatorOfferedMarriages ?? Array.Empty<PlayerPartyMarriageOfferData>();
        ResponderOfferedMarriages = session.ResponderOfferedMarriages ?? Array.Empty<PlayerPartyMarriageOfferData>();
        InitiatorOfferedShips = session.InitiatorOfferedShips ?? Array.Empty<string>();
        ResponderOfferedShips = session.ResponderOfferedShips ?? Array.Empty<string>();
        Proposal = session.Proposal;
        IsHostile = session.IsHostile;
        ActorPartyId = actorPartyId;
        TargetKingdom = session.TargetKingdom;
        MercenaryAwardMultiplier = session.MercenaryAwardMultiplier;
    }
}

internal class PlayerPartyInteractionOutcomeHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<PlayerPartyInteractionOutcomeHandler>();

    private readonly IObjectManager objectManager;
    private readonly IKingdomMembershipState kingdomMembershipState;
    private readonly IClanJoinRules clanJoinRules;
    private readonly IClanLeaveRules clanLeaveRules;
    private readonly IPlayerMarriageRules playerMarriageRules;
    private readonly IMarriageCompletion marriageCompletion;
    private readonly IPlayerDivorceRules playerDivorceRules;
    private readonly IPlayerMapTracking mapTracking;
    private readonly IKingdomClanLimit kingdomClanLimit;
    private readonly IExecutionCampaignBehaviorInterface executionInterface;
    private readonly IAnchorPointInterface anchorPointInterface;

    public PlayerPartyInteractionOutcomeHandler(
        IObjectManager objectManager,
        IKingdomMembershipState kingdomMembershipState,
        IClanJoinRules clanJoinRules,
        IClanLeaveRules clanLeaveRules,
        IPlayerMarriageRules playerMarriageRules,
        IMarriageCompletion marriageCompletion,
        IPlayerDivorceRules playerDivorceRules,
        IPlayerMapTracking mapTracking,
        IKingdomClanLimit kingdomClanLimit,
        IExecutionCampaignBehaviorInterface executionInterface,
        IAnchorPointInterface anchorPointInterface)
    {
        this.objectManager = objectManager;
        this.kingdomMembershipState = kingdomMembershipState;
        this.clanJoinRules = clanJoinRules;
        this.clanLeaveRules = clanLeaveRules;
        this.playerMarriageRules = playerMarriageRules;
        this.marriageCompletion = marriageCompletion;
        this.playerDivorceRules = playerDivorceRules;
        this.mapTracking = mapTracking;
        this.kingdomClanLimit = kingdomClanLimit;
        this.executionInterface = executionInterface;
        this.anchorPointInterface = anchorPointInterface;
    }

    public bool Handle(PlayerPartyInteractionOutcome outcome, out PlayerPartyTradeRefusedReason tradeRefusedReason)
    {
        tradeRefusedReason = PlayerPartyTradeRefusedReason.None;
        switch (outcome.OutcomeType)
        {
            case PlayerPartyInteractionOutcomeType.TradeAccepted:
                tradeRefusedReason = HandleTradeAccepted(outcome);
                return tradeRefusedReason == PlayerPartyTradeRefusedReason.None;
            case PlayerPartyInteractionOutcomeType.ClanJoinAccepted:
                return HandleClanJoinAccepted(outcome);
            case PlayerPartyInteractionOutcomeType.VassalAccepted:
                return HandleVassalAccepted(outcome);
            case PlayerPartyInteractionOutcomeType.MercenaryAccepted:
                return HandleMercenaryAccepted(outcome);
            case PlayerPartyInteractionOutcomeType.ClanLeft:
            case PlayerPartyInteractionOutcomeType.ClanMemberRemoved:
                return HandleClanDeparture(outcome);
            case PlayerPartyInteractionOutcomeType.MarriageAccepted:
                return HandleMarriageAccepted(outcome);
            case PlayerPartyInteractionOutcomeType.Divorced:
            case PlayerPartyInteractionOutcomeType.DivorcedAndLeftClan:
                return HandleDivorce(outcome);
            case PlayerPartyInteractionOutcomeType.MapTrackingAccepted:
                return SetMapTracking(outcome, isTracking: true);
            case PlayerPartyInteractionOutcomeType.MapTrackingStopped:
                return SetMapTracking(outcome, isTracking: false);
            default:
                return true;
        }
    }

    private bool SetMapTracking(PlayerPartyInteractionOutcome outcome, bool isTracking) =>
        objectManager.TryGetObjectWithLogging(outcome.InitiatorPartyId, out PartyBase initiatorParty) &&
        objectManager.TryGetObjectWithLogging(outcome.ResponderPartyId, out PartyBase responderParty) &&
        mapTracking.SetTracking(initiatorParty.MobileParty, responderParty.MobileParty, isTracking);

    private bool HandleClanDeparture(PlayerPartyInteractionOutcome outcome)
    {
        try
        {
            bool result = false;
            RunOnGameThread(() => result = ApplyClanDeparture(outcome), "Apply player-party clan departure");
            return result;
        }
        catch (Exception e)
        {
            Logger.Error(e,
                "Failed to apply player-party clan departure. SessionId={SessionId}, InitiatorPartyId={InitiatorPartyId}, ResponderPartyId={ResponderPartyId}",
                outcome.SessionId,
                outcome.InitiatorPartyId,
                outcome.ResponderPartyId);
            return false;
        }
    }

    private bool ApplyClanDeparture(PlayerPartyInteractionOutcome outcome)
    {
        if (!TryGetSessionParties(outcome, outcome.ActorPartyId, out var actorParty, out var otherParty)) return false;

        var actor = actorParty.LeaderHero;
        var other = otherParty.LeaderHero;
        bool isRemoval = outcome.OutcomeType == PlayerPartyInteractionOutcomeType.ClanMemberRemoved;
        var member = isRemoval ? other : actor;
        var allowed = actor?.Clan != null && actor.Clan == other?.Clan &&
            (isRemoval ? clanLeaveRules.CanRemove(actor, member) : clanLeaveRules.CanLeave(member));

        return allowed && clanLeaveRules.TryApply(member, isRemoval);
    }

    private bool HandleMarriageAccepted(PlayerPartyInteractionOutcome outcome)
    {
        try
        {
            bool result = false;
            RunOnGameThread(() => result = ApplyMarriage(outcome), "Apply player-party marriage");
            return result;
        }
        catch (Exception e)
        {
            Logger.Error(e,
                "Failed to apply player-party marriage. SessionId={SessionId}, InitiatorPartyId={InitiatorPartyId}, ResponderPartyId={ResponderPartyId}",
                outcome.SessionId,
                outcome.InitiatorPartyId,
                outcome.ResponderPartyId);
            return false;
        }
    }

    private bool ApplyMarriage(PlayerPartyInteractionOutcome outcome)
    {
        if (outcome.IsHostile ||
            !objectManager.TryGetObjectWithLogging(outcome.InitiatorPartyId, out PartyBase initiatorParty) ||
            !objectManager.TryGetObjectWithLogging(outcome.ResponderPartyId, out PartyBase responderParty)) return false;

        if (outcome.Proposal != PlayerPartyInteractionProposal.PatrilinealMarriage &&
            outcome.Proposal != PlayerPartyInteractionProposal.MatrilinealMarriage) return false;

        return playerMarriageRules.TryApply(
            initiatorParty.LeaderHero,
            responderParty.LeaderHero,
            outcome.Proposal == PlayerPartyInteractionProposal.MatrilinealMarriage);
    }

    private bool HandleDivorce(PlayerPartyInteractionOutcome outcome)
    {
        try
        {
            bool result = false;
            RunOnGameThread(() => result = ApplyDivorce(outcome), "Apply player-party divorce");
            return result;
        }
        catch (Exception e)
        {
            Logger.Error(e,
                "Failed to apply player-party divorce. SessionId={SessionId}, InitiatorPartyId={InitiatorPartyId}, ResponderPartyId={ResponderPartyId}",
                outcome.SessionId,
                outcome.InitiatorPartyId,
                outcome.ResponderPartyId);
            return false;
        }
    }

    private bool ApplyDivorce(PlayerPartyInteractionOutcome outcome)
    {
        if (!TryGetSessionParties(outcome, outcome.ActorPartyId, out var actorParty, out var otherParty)) return false;

        return playerDivorceRules.TryApply(actorParty.LeaderHero, otherParty.LeaderHero,
            outcome.OutcomeType == PlayerPartyInteractionOutcomeType.DivorcedAndLeftClan);
    }

    private bool TryGetSessionParties(
        PlayerPartyInteractionOutcome outcome,
        string actorPartyId,
        out PartyBase actorParty,
        out PartyBase otherParty)
    {
        actorParty = null;
        otherParty = null;

        string otherPartyId;
        if (actorPartyId == outcome.InitiatorPartyId)
            otherPartyId = outcome.ResponderPartyId;
        else if (actorPartyId == outcome.ResponderPartyId)
            otherPartyId = outcome.InitiatorPartyId;
        else
            return false;

        return objectManager.TryGetObjectWithLogging(actorPartyId, out actorParty) &&
            objectManager.TryGetObjectWithLogging(otherPartyId, out otherParty);
    }

    private bool HandleVassalAccepted(PlayerPartyInteractionOutcome outcome)
    {
        try
        {
            bool result = false;
            RunOnGameThread(() => result = ApplyVassalage(outcome), "Apply player-party vassalage");
            return result;
        }
        catch (Exception e)
        {
            Logger.Error(e,
                "Failed to apply player-party vassalage. SessionId={SessionId}, InitiatorPartyId={InitiatorPartyId}, ResponderPartyId={ResponderPartyId}",
                outcome.SessionId,
                outcome.InitiatorPartyId,
                outcome.ResponderPartyId);
            return false;
        }
    }

    private bool ApplyVassalage(PlayerPartyInteractionOutcome outcome)
    {
        if (!objectManager.TryGetObject(outcome.InitiatorPartyId, out PartyBase initiatorParty))
        {
            Logger.Warning("Unable to apply player-party vassalage: initiator party not found. PartyId={PartyId}", outcome.InitiatorPartyId);
            return false;
        }

        if (!objectManager.TryGetObject(outcome.ResponderPartyId, out PartyBase responderParty))
        {
            Logger.Warning("Unable to apply player-party vassalage: responder party not found. PartyId={PartyId}", outcome.ResponderPartyId);
            return false;
        }

        var initiatorClan = initiatorParty.LeaderHero?.Clan ?? initiatorParty.MobileParty?.ActualClan;
        var responderHero = responderParty.LeaderHero;
        var targetKingdom = responderHero?.Clan?.Kingdom;
        var previousKingdom = initiatorClan?.Kingdom;
        if (initiatorClan == null ||
            initiatorClan.Tier < Campaign.Current.Models.ClanTierModel.VassalEligibleTier ||
            responderHero?.IsKingdomLeader != true ||
            targetKingdom?.RulingClan != responderHero.Clan ||
            (initiatorClan.Kingdom != null && !initiatorClan.IsUnderMercenaryService) ||
            targetKingdom != outcome.TargetKingdom)
        {
            Logger.Warning(
                "Unable to apply player-party vassalage: eligibility changed before acceptance. InitiatorPartyId={InitiatorPartyId}, ResponderPartyId={ResponderPartyId}",
                outcome.InitiatorPartyId,
                outcome.ResponderPartyId);
            return false;
        }
        if (kingdomClanLimit.RefusesJoin(initiatorClan, targetKingdom, asMercenary: false, ModConfigProvider.ModOptions))
        {
            Logger.Warning("Rejected player-party vassalage for clan {ClanId} because kingdom {KingdomId} has maxClansPerKingdom clans", initiatorClan.StringId, targetKingdom.StringId);
            return false;
        }
        if (initiatorClan.Kingdom == targetKingdom)
        {
            if (!initiatorClan.IsUnderMercenaryService)
            {
                Logger.Warning("Rejected vassal service request because clan {ClanId} already belongs to kingdom {KingdomId}", initiatorClan, targetKingdom);
                return false;
            }

            EndMercenaryServiceAction.EndByBecomingVassal(initiatorClan);
        }
        else
        {
            if (initiatorClan.Kingdom != null)
            {
                if (!initiatorClan.IsUnderMercenaryService)
                {
                    Logger.Warning("Rejected vassal service request because clan {ClanId} already belongs to another kingdom", initiatorClan);
                    return false;
                }

                EndMercenaryServiceAction.EndByLeavingKingdom(initiatorClan);
            }

            ChangeKingdomAction.ApplyByJoinToKingdom(initiatorClan, targetKingdom);
        }

        if (initiatorClan.Kingdom != targetKingdom || initiatorClan.IsUnderMercenaryService)
        {
            Logger.Error("Vassal service did not place clan {ClanId} in kingdom {KingdomId}", initiatorClan, targetKingdom);
            return false;
        }

        kingdomMembershipState.MoveClanToKingdom(
            previousKingdom,
            targetKingdom,
            initiatorClan,
            publishCollectionChanges: true,
            republishExistingCollections: true);
        if (!targetKingdom.Clans.Contains(initiatorClan))
        {
            Logger.Error("Vassal service did not add clan {ClanId} to kingdom {KingdomId} collections", initiatorClan, targetKingdom);
            return false;
        }
        return true;
    }

    private bool HandleClanJoinAccepted(PlayerPartyInteractionOutcome outcome)
    {
        try
        {
            bool result = false;
            RunOnGameThread(() => result = ApplyClanJoin(outcome), "Apply player-party clan join");
            return result;
        }
        catch (Exception e)
        {
            Logger.Error(e,
                "Failed to apply player-party clan join. SessionId={SessionId}, InitiatorPartyId={InitiatorPartyId}, ResponderPartyId={ResponderPartyId}",
                outcome.SessionId,
                outcome.InitiatorPartyId,
                outcome.ResponderPartyId);
            return false;
        }
    }

    private PlayerPartyTradeRefusedReason HandleTradeAccepted(PlayerPartyInteractionOutcome outcome)
    {
        try
        {
            var refusal = PlayerPartyTradeRefusedReason.Error;
            RunOnGameThread(() => refusal = ApplyAcceptedTrade(outcome), "Apply player-party trade");
            return refusal;
        }
        catch (Exception e)
        {
            Logger.Error(e,
                "Failed to apply player-party trade. SessionId={SessionId}, InitiatorPartyId={InitiatorPartyId}, ResponderPartyId={ResponderPartyId}",
                outcome.SessionId,
                outcome.InitiatorPartyId,
                outcome.ResponderPartyId);
            return PlayerPartyTradeRefusedReason.Error;
        }
    }

    private bool ApplyClanJoin(PlayerPartyInteractionOutcome outcome)
    {
        if (!objectManager.TryGetObject(outcome.InitiatorPartyId, out PartyBase initiatorParty))
        {
            Logger.Warning("Unable to apply player-party clan join: initiator party not found. PartyId={PartyId}", outcome.InitiatorPartyId);
            return false;
        }

        if (!objectManager.TryGetObject(outcome.ResponderPartyId, out PartyBase responderParty))
        {
            Logger.Warning("Unable to apply player-party clan join: responder party not found. PartyId={PartyId}", outcome.ResponderPartyId);
            return false;
        }

        var initiatorHero = initiatorParty.LeaderHero;
        var responderClan = responderParty.LeaderHero?.Clan;
        if (initiatorHero == null || responderClan == null)
        {
            Logger.Warning(
                "Unable to apply player-party clan join: missing initiator hero or responder clan. InitiatorPartyId={InitiatorPartyId}, ResponderPartyId={ResponderPartyId}",
                outcome.InitiatorPartyId,
                outcome.ResponderPartyId);
            return false;
        }

        clanJoinRules.Apply(initiatorHero, responderClan);
        return true;
    }

    private bool HandleMercenaryAccepted(PlayerPartyInteractionOutcome outcome)
    {
        try
        {
            bool result = false;
            RunOnGameThread(() => result = ApplyMercenaryJoin(outcome), "Apply player-party Mercenary join");
            return result;
        }
        catch (Exception e)
        {
            Logger.Error(e,
                "Failed to apply player-party mercenary join. SessionId={SessionId}, InitiatorPartyId={InitiatorPartyId}, ResponderPartyId={ResponderPartyId}",
                outcome.SessionId,
                outcome.InitiatorPartyId,
                outcome.ResponderPartyId);
            return false;
        }
    }

    private bool ApplyMercenaryJoin(PlayerPartyInteractionOutcome outcome)
    {
        if (!objectManager.TryGetObject(outcome.InitiatorPartyId, out PartyBase initiatorParty))
        {
            Logger.Warning("Unable to apply player-party mercenary: initiator party not found. PartyId={PartyId}", outcome.InitiatorPartyId);
            return false;
        }

        if (!objectManager.TryGetObject(outcome.ResponderPartyId, out PartyBase responderParty))
        {
            Logger.Warning("Unable to apply player-party mercenary: responder party not found. PartyId={PartyId}", outcome.ResponderPartyId);
            return false;
        }

        var initiatorClan = initiatorParty.LeaderHero?.Clan ?? initiatorParty.MobileParty?.ActualClan;
        var responderHero = responderParty.LeaderHero;
        var targetKingdom = responderHero?.Clan?.Kingdom;
        List<IFaction> playerwars = new List<IFaction>();
        List<IFaction> warsOfFactionToJoin = new List<IFaction>();
        float strengthThresholdForNonMutualWarsToBeIgnoredToJoinKingdom = Campaign.Current.Models.DiplomacyModel.GetStrengthThresholdForNonMutualWarsToBeIgnoredToJoinKingdom(targetKingdom);
        foreach (var kingdom in Kingdom.All)
        {
            if (initiatorClan.MapFaction.IsAtWarWith(kingdom) && kingdom.CurrentTotalStrength > strengthThresholdForNonMutualWarsToBeIgnoredToJoinKingdom)
            {
                playerwars.Add(kingdom);
            }
            if (targetKingdom.IsAtWarWith(kingdom))
            {
                warsOfFactionToJoin.Add(kingdom);
            }
        }

        if (initiatorClan == null
            || initiatorParty.LeaderHero != initiatorClan.Leader
            || targetKingdom == null
            || initiatorClan.Tier < Campaign.Current.Models.ClanTierModel.MercenaryEligibleTier
            || (initiatorClan.IsUnderMercenaryService && initiatorClan.Kingdom == targetKingdom)
            || !initiatorClan.Settlements.IsEmpty<Settlement>()
            || initiatorParty.LeaderHero.GetRelation(responderHero) < (float)Campaign.Current.Models.DiplomacyModel.MinimumRelationWithConversationCharacterToJoinKingdom
            || (initiatorClan.MapFaction.IsKingdomFaction && !initiatorClan.IsUnderMercenaryService)
            || initiatorClan.IsAtWarWith(targetKingdom)
            || warsOfFactionToJoin.Intersect(playerwars).Count<IFaction>() != playerwars.Count
            || targetKingdom != outcome.TargetKingdom)
        {
            Logger.Warning(
                "Unable to apply player-party mercenary: eligibility changed before acceptance. InitiatorPartyId={InitiatorPartyId}, ResponderPartyId={ResponderPartyId}",
            outcome.InitiatorPartyId,
            outcome.ResponderPartyId);
            return false;
        }
        if (kingdomClanLimit.RefusesJoin(initiatorClan, targetKingdom, asMercenary: true, ModConfigProvider.ModOptions))
        {
            Logger.Warning("Rejected player-party mercenary for clan {ClanId} because kingdom {KingdomId} has maxClansPerKingdom clans", initiatorClan.StringId, targetKingdom.StringId);
            return false;
        }
        int awardMultiplier = outcome.MercenaryAwardMultiplier;
        ChangeKingdomAction.ApplyByJoinFactionAsMercenary(initiatorClan, targetKingdom, default, awardMultiplier, true);
        GainKingdomInfluenceAction.ApplyForJoiningFaction(initiatorClan.Leader, 5f);
        return true;
    }
    private PlayerPartyTradeRefusedReason ApplyAcceptedTrade(PlayerPartyInteractionOutcome outcome)
    {
        if (!objectManager.TryGetObject(outcome.InitiatorPartyId, out PartyBase initiatorParty))
        {
            Logger.Warning("Unable to apply player-party trade: initiator party not found. PartyId={PartyId}", outcome.InitiatorPartyId);
            return PlayerPartyTradeRefusedReason.PartyMissing;
        }

        if (!objectManager.TryGetObject(outcome.ResponderPartyId, out PartyBase responderParty))
        {
            Logger.Warning("Unable to apply player-party trade: responder party not found. PartyId={PartyId}", outcome.ResponderPartyId);
            return PlayerPartyTradeRefusedReason.PartyMissing;
        }

        var initiatorOffer = BuildAcceptedOffer(
            initiatorParty,
            outcome.InitiatorOfferedItems,
            outcome.InitiatorOfferedTroops,
            outcome.InitiatorOfferedGold,
            outcome.InitiatorOfferedFiefs,
            outcome.InitiatorOfferedPrisoners,
            outcome.InitiatorOfferedShips);
        var responderOffer = BuildAcceptedOffer(
            responderParty,
            outcome.ResponderOfferedItems,
            outcome.ResponderOfferedTroops,
            outcome.ResponderOfferedGold,
            outcome.ResponderOfferedFiefs,
            outcome.ResponderOfferedPrisoners,
            outcome.ResponderOfferedShips);

        // Either party can have gone to sea, or lost ships in a battle, while the trade was open.
        if (!PlayerPartyShipBarterable.KeepsShipAtSea(initiatorParty, initiatorOffer.Ships.Count, responderOffer.Ships.Count) ||
            !PlayerPartyShipBarterable.KeepsShipAtSea(responderParty, responderOffer.Ships.Count, initiatorOffer.Ships.Count))
        {
            Logger.Warning("Unable to apply player-party trade: a party at sea would be left without a ship. InitiatorPartyId={InitiatorPartyId}, ResponderPartyId={ResponderPartyId}",
                outcome.InitiatorPartyId, outcome.ResponderPartyId);
            return PlayerPartyTradeRefusedReason.LastShipAtSea;
        }

        // Check marriages before applying anything, otherwise a hero offered as a troop has already moved party and fails the check.
        var marriages = new List<(Hero Hero, Hero Spouse, Action Marry)>();
        if (!TryAddMarriages(initiatorParty, responderParty, outcome.InitiatorOfferedMarriages, marriages) ||
            !TryAddMarriages(responderParty, initiatorParty, outcome.ResponderOfferedMarriages, marriages)) return PlayerPartyTradeRefusedReason.MarriageUnavailable;

        // The leaders or the feud can change while the trade is open, so the trade is refused instead of going through without its settlement
        var feudRefusal = GetBloodFeudRefusal(outcome, initiatorParty, responderParty, out var feudClans);
        if (feudRefusal != PlayerPartyTradeRefusedReason.None) return feudRefusal;

        foreach (var marriage in marriages)
        {
            marriage.Marry();
            if (!marriageCompletion.IsComplete(marriage.Hero, marriage.Spouse))
                return PlayerPartyTradeRefusedReason.MarriageUnavailable;
        }

        ApplyOffer(initiatorParty, responderParty, initiatorOffer);
        ApplyOffer(responderParty, initiatorParty, responderOffer);

        // Where each fleet anchors depends on the ships it ends with, so this runs once both offers have moved theirs.
        if (initiatorOffer.Ships.Count > 0 || responderOffer.Ships.Count > 0)
        {
            anchorPointInterface.ResetAnchorIfNoShips(initiatorParty.MobileParty);
            anchorPointInterface.ResetAnchorIfNoShips(responderParty.MobileParty);
            anchorPointInterface.AnchorUnanchoredFleetAtNearestPort(initiatorParty.MobileParty);
            anchorPointInterface.AnchorUnanchoredFleetAtNearestPort(responderParty.MobileParty);
        }

        if (outcome.InitiatorOfferedPeace && outcome.ResponderOfferedPeace)
        {
            ApplyPeace(initiatorParty, responderParty);
        }

        if (feudClans.HasValue)
        {
            executionInterface.SettleBloodFeudByAgreement(feudClans.Value.Initiator, feudClans.Value.Responder);
        }

        return PlayerPartyTradeRefusedReason.None;
    }

    private PlayerPartyTradeRefusedReason GetBloodFeudRefusal(PlayerPartyInteractionOutcome outcome, PartyBase initiatorParty, PartyBase responderParty, out (Clan Initiator, Clan Responder)? feudClans)
    {
        feudClans = null;
        if (!outcome.InitiatorOfferedBloodFeudSettlement || !outcome.ResponderOfferedBloodFeudSettlement) return PlayerPartyTradeRefusedReason.None;

        if (!PlayerPartyBloodFeudBarterable.TryGetLeaderClans(initiatorParty, responderParty, out var initiatorClan, out var responderClan))
        {
            Logger.Warning("Unable to apply player-party trade: a party leader no longer leads their clan, so the blood feud can't be settled. InitiatorPartyId={InitiatorPartyId}, ResponderPartyId={ResponderPartyId}",
                outcome.InitiatorPartyId, outcome.ResponderPartyId);
            return PlayerPartyTradeRefusedReason.BloodFeudLeaderChanged;
        }
        if (!executionInterface.CanSettleBloodFeudByAgreement(initiatorClan, responderClan))
        {
            Logger.Warning("Unable to apply player-party trade: the blood feud it settles ended before acceptance. InitiatorPartyId={InitiatorPartyId}, ResponderPartyId={ResponderPartyId}",
                outcome.InitiatorPartyId, outcome.ResponderPartyId);
            return PlayerPartyTradeRefusedReason.BloodFeudEnded;
        }

        feudClans = (initiatorClan, responderClan);
        return PlayerPartyTradeRefusedReason.None;
    }

    private bool TryAddMarriages(PartyBase sourceParty, PartyBase targetParty, PlayerPartyMarriageOfferData[] offeredMarriages, List<(Hero Hero, Hero Spouse, Action Marry)> marriages)
    {
        foreach (var offer in offeredMarriages)
        {
            if (!objectManager.TryGetObjectWithLogging(offer.HeroId, out Hero hero)) return false;
            if (!objectManager.TryGetObjectWithLogging(offer.SpouseId, out Hero spouse)) return false;

            // Both players can offer a marriage for the same hero before either update arrives.
            bool heroAlreadyMarrying = marriages.Any(marriage =>
                marriage.Hero == hero || marriage.Spouse == hero || marriage.Hero == spouse || marriage.Spouse == spouse);

            if (heroAlreadyMarrying || !PlayerPartyMarriageBarterable.CanOfferMarriage(sourceParty, targetParty, hero, spouse))
            {
                Logger.Warning(
                    "Unable to apply player-party trade marriage: eligibility changed before acceptance. HeroId={HeroId}, SpouseId={SpouseId}",
                    offer.HeroId,
                    offer.SpouseId);
                return false;
            }

            // Resolve the destination for every pair before trading anything, keeping the player first.
            if (spouse.IsPlayerHero()) (hero, spouse) = (spouse, hero);
            if (!marriageCompletion.TryPrepare(hero, spouse, out var marry)) return false;
            marriages.Add((hero, spouse, marry));
        }

        return true;
    }

    private static void ApplyPeace(PartyBase initiatorParty, PartyBase responderParty)
    {
        if (!PlayerPartyPeaceBarterable.CanOfferPeace(initiatorParty, responderParty)) return;

        var initiatorFaction = PlayerPartyPeaceBarterable.GetMapFaction(initiatorParty);
        var responderFaction = PlayerPartyPeaceBarterable.GetMapFaction(responderParty);
        if (initiatorFaction == null || responderFaction == null || initiatorFaction == responderFaction) return;

        // Vanilla reads Hero.MainHero.MapFaction before dispatching the peace event.
        using (new MainHeroSubstitutionScope(initiatorParty.LeaderHero, initiatorParty.MobileParty))
        {
            MakePeaceAction.Apply(initiatorFaction, responderFaction);
        }
    }

    private AcceptedTradeOffer BuildAcceptedOffer(
        PartyBase sourceParty,
        ItemRosterElementData[] offeredItems,
        TroopRosterElementData[] offeredTroops,
        int offeredGold,
        string[] offeredFiefs,
        TroopRosterElementData[] offeredPrisoners,
        string[] offeredShips)
    {
        var offer = new AcceptedTradeOffer
        {
            Gold = Math.Max(0, Math.Min(offeredGold, sourceParty.LeaderHero?.Gold ?? 0))
        };

        AddItemTransfers(offer, sourceParty, offeredItems);
        AddTroopTransfers(offer, sourceParty, offeredTroops);
        AddFiefTransfers(offer, sourceParty, offeredFiefs);
        AddPrisonerTransfers(offer, sourceParty, offeredPrisoners);
        AddShipTransfers(offer, sourceParty, offeredShips);

        return offer;
    }

    // A ship sunk, sold or traded away while the trade was open is left out, like an item no longer in the roster.
    private void AddShipTransfers(AcceptedTradeOffer offer, PartyBase sourceParty, string[] offeredShips)
    {
        foreach (var shipId in offeredShips.Distinct())
        {
            // Not TryGetObjectWithLogging, because a ship sunk while the trade was open is expected and not an error.
            if (!objectManager.TryGetObject(shipId, out Ship ship) || ship.Owner != sourceParty || !PlayerPartyShipBarterable.CanOfferShip(ship))
            {
                Logger.Warning("Left an offered ship out of a player-party trade because it no longer exists, changed owner or can no longer be traded. ShipId={ShipId}, PartyId={PartyId}",
                    shipId, sourceParty.Id);
                continue;
            }

            offer.Ships.Add(ship);
        }
    }

    private void AddItemTransfers(AcceptedTradeOffer offer, PartyBase sourceParty, ItemRosterElementData[] offeredItems)
    {
        var requestedItems = BuildItemRequests(offeredItems);
        foreach (var request in requestedItems.Values)
        {
            if (!TryResolveEquipmentElement(request.ItemObjectData, out var equipmentElement)) continue;

            var amount = Math.Min(request.Amount, GetItemAmount(sourceParty.ItemRoster, equipmentElement));
            if (amount <= 0) continue;

            offer.Items.Add(new ItemTransfer(equipmentElement, amount));
        }
    }

    private void AddTroopTransfers(AcceptedTradeOffer offer, PartyBase sourceParty, TroopRosterElementData[] offeredTroops)
    {
        var requestedTroops = BuildTroopRequests(offeredTroops);
        foreach (var request in requestedTroops.Values)
        {
            if (!objectManager.TryGetObjectWithLogging(request.Data.CharacterId, out CharacterObject character))
                continue;
            if (character == sourceParty.LeaderHero?.CharacterObject)
                continue;

            if (!TrySplitStack(sourceParty.MemberRoster, character, request.Number, out var stack, out var amount, out var wounded))
                continue;

            var xp = Math.Min(request.Xp, stack.Xp);

            offer.Troops.Add(new TroopTransfer(character, amount, wounded, xp));
        }
    }

    private void AddFiefTransfers(AcceptedTradeOffer offer, PartyBase sourceParty, string[] offeredFiefs)
    {
        if (sourceParty.LeaderHero == null) return;
        if (offeredFiefs == null) return;

        var seenFiefs = new HashSet<string>();
        foreach (var fiefId in offeredFiefs)
        {
            if (string.IsNullOrEmpty(fiefId)) continue;
            if (!seenFiefs.Add(fiefId)) continue;
            if (!objectManager.TryGetObject(fiefId, out Settlement settlement)) continue;
            if (settlement.OwnerClan?.Leader != sourceParty.LeaderHero) continue;

            offer.Fiefs.Add(settlement);
        }
    }

    private void AddPrisonerTransfers(AcceptedTradeOffer offer, PartyBase sourceParty, TroopRosterElementData[] offeredPrisoners)
    {
        var requestedPrisoners = BuildTroopRequests(offeredPrisoners);
        foreach (var request in requestedPrisoners.Values)
        {
            if (!objectManager.TryGetObjectWithLogging(request.Data.CharacterId, out CharacterObject character))
                continue;

            if (!TrySplitStack(sourceParty.PrisonRoster, character, request.Number, out _, out var amount, out var wounded))
                continue;

            offer.Prisoners.Add(new PrisonerTransfer(character, amount, wounded));
        }
    }

    // Caps the requested amount at the stack. The wounded go first, like when a player gives men away on vanilla's party screen.
    private static bool TrySplitStack(
        TroopRoster roster,
        CharacterObject character,
        int requested,
        out TroopRosterElement stack,
        out int amount,
        out int wounded)
    {
        stack = default;
        amount = 0;
        wounded = 0;

        var index = roster.FindIndexOfTroop(character);
        if (index < 0) return false;

        stack = roster.GetElementCopyAtIndex(index);
        amount = Math.Min(requested, stack.Number);
        wounded = Math.Min(amount, stack.WoundedNumber);
        return amount > 0;
    }

    private void ApplyOffer(PartyBase sourceParty, PartyBase destinationParty, AcceptedTradeOffer offer)
    {
        ApplyGold(sourceParty, destinationParty, offer.Gold);
        ApplyItems(sourceParty, destinationParty, offer.Items);
        ApplyTroops(sourceParty, destinationParty, offer.Troops);
        ApplyPrisoners(sourceParty, destinationParty, offer.Prisoners);
        ApplyFiefs(destinationParty, offer.Fiefs);
        ApplyShips(destinationParty, offer.Ships);
    }

    // The transfer fires OnShipOwnerChanged, where the figurehead patch removes a figurehead that changes clan, like vanilla.
    private static void ApplyShips(PartyBase destinationParty, List<Ship> ships)
    {
        foreach (var ship in ships)
            ChangeShipOwnerAction.ApplyByTransferring(destinationParty, ship);
    }

    private static void ApplyGold(PartyBase sourceParty, PartyBase destinationParty, int amount)
    {
        if (amount <= 0) return;
        var giver = sourceParty.LeaderHero;
        var recipient = destinationParty.LeaderHero;
        if (giver == null || recipient == null) return;

        var giverAfter = giver.Gold - amount;
        var recipientAfter = Math.Min((long)recipient.Gold + amount, int.MaxValue);
        try
        {
            GiveGoldAction.ApplyBetweenCharacters(giver, recipient, amount, false);
        }
        catch (Exception exception) when (giver.Gold == giverAfter && recipient.Gold == recipientAfter)
        {
            // OnHeroOrPartyTradedGold runs after both balances change. Finish the other terms of the accepted trade.
            Logger.Error(exception, "Interrupted player trade notification after payment");
        }
    }

    private static void ApplyItems(PartyBase sourceParty, PartyBase destinationParty, List<ItemTransfer> transfers)
    {
        foreach (var transfer in transfers)
        {
            sourceParty.ItemRoster.AddToCounts(transfer.EquipmentElement, -transfer.Amount);
            destinationParty.ItemRoster.AddToCounts(transfer.EquipmentElement, transfer.Amount);
        }
    }

    private static void ApplyTroops(PartyBase sourceParty, PartyBase destinationParty, List<TroopTransfer> transfers)
    {
        foreach (var transfer in transfers)
        {
            var character = transfer.Character;
            // A hero offered both as a spouse and as a troop may already have left this roster.
            if (character.IsHero && !sourceParty.MemberRoster.Contains(character)) continue;
            if (character.IsHero && character.HeroObject.IsWanderer)
            {
                var companion = character.HeroObject;

                // Skip clan remove/re-add to support same two players in the same clan trading companions
                if (sourceParty.MobileParty.ActualClan != destinationParty.MobileParty.ActualClan)
                {
                    // Use ApplyAfterQuest to avoid doing extra logic for making the companion fugitive and resetting equipment
                    RemoveCompanionAction.ApplyAfterQuest(sourceParty.MobileParty.ActualClan, companion);

                    companion.CompanionOf = destinationParty.MobileParty.ActualClan;
                    CampaignEventDispatcher.Instance.OnNewCompanionAdded(companion);
                }

                AddHeroToPartyAction.Apply(companion, destinationParty.MobileParty);
                continue;
            }

            sourceParty.MemberRoster.AddToCounts(
                transfer.Character,
                -transfer.Amount,
                false,
                -transfer.WoundedNumber,
                -transfer.Xp,
                true,
                -1);
            destinationParty.MemberRoster.AddToCounts(
                transfer.Character,
                transfer.Amount,
                false,
                transfer.WoundedNumber,
                transfer.Xp,
                true,
                -1);
        }
    }

    private static void ApplyPrisoners(PartyBase sourceParty, PartyBase destinationParty, List<PrisonerTransfer> transfers)
    {
        foreach (var transfer in transfers)
        {
            // TransferPrisonerAction mistakes a troop, whose HeroObject is null, for the host's null MainHero and only sets PlayerCaptivity, so stacks move by roster.
            if (!transfer.Character.IsHero)
            {
                sourceParty.PrisonRoster.AddToCounts(transfer.Character, -transfer.Amount, false, -transfer.WoundedNumber);
                destinationParty.PrisonRoster.AddToCounts(transfer.Character, transfer.Amount, false, transfer.WoundedNumber);
                continue;
            }

            for (var i = 0; i < transfer.Amount; i++)
                TransferPrisonerAction.Apply(transfer.Character, sourceParty, destinationParty);
        }
    }

    private static void ApplyFiefs(PartyBase destinationParty, List<Settlement> fiefs)
    {
        if (destinationParty.LeaderHero == null) return;

        foreach (var fief in fiefs)
            ChangeOwnerOfSettlementAction.ApplyByBarter(destinationParty.LeaderHero, fief);
    }

    private Dictionary<string, ItemRequest> BuildItemRequests(ItemRosterElementData[] offeredItems)
    {
        var result = new Dictionary<string, ItemRequest>();
        if (offeredItems == null) return result;

        foreach (var offeredItem in offeredItems)
        {
            if (offeredItem.Amount <= 0) continue;

            var key = GetItemKey(offeredItem.ItemObjectData);
            if (result.TryGetValue(key, out var request))
            {
                result[key] = new ItemRequest(offeredItem.ItemObjectData, request.Amount + offeredItem.Amount);
            }
            else
            {
                result[key] = new ItemRequest(offeredItem.ItemObjectData, offeredItem.Amount);
            }
        }

        return result;
    }

    private Dictionary<uint, TroopRequest> BuildTroopRequests(TroopRosterElementData[] offeredTroops)
    {
        var result = new Dictionary<uint, TroopRequest>();
        if (offeredTroops == null) return result;

        foreach (var offeredTroop in offeredTroops)
        {
            if (offeredTroop.Number <= 0) continue;

            if (result.TryGetValue(offeredTroop.CharacterId, out var request))
            {
                result[offeredTroop.CharacterId] = new TroopRequest(
                    offeredTroop,
                    request.Number + offeredTroop.Number,
                    request.Xp + offeredTroop.Xp);
            }
            else
            {
                result[offeredTroop.CharacterId] = new TroopRequest(
                    offeredTroop,
                    offeredTroop.Number,
                    offeredTroop.Xp);
            }
        }

        return result;
    }

    private bool TryResolveEquipmentElement(ItemObjectData itemObjectData, out EquipmentElement equipmentElement)
    {
        equipmentElement = default;

        if (!objectManager.TryGetObject(itemObjectData.ItemObjectId, out ItemObject itemObject))
            return false;

        ItemModifier itemModifier = null;
        if (!itemObjectData.ItemModifierNull &&
            !objectManager.TryGetObject(itemObjectData.ItemModifierId, out itemModifier))
            return false;

        equipmentElement = new EquipmentElement(itemObject, itemModifier);
        return true;
    }

    private static int GetItemAmount(ItemRoster itemRoster, EquipmentElement equipmentElement)
    {
        if (itemRoster == null) return 0;

        foreach (var item in itemRoster)
        {
            if (item.EquipmentElement.Equals(equipmentElement))
                return item.Amount;
        }

        return 0;
    }

    private static string GetItemKey(ItemObjectData itemObjectData)
        => $"{itemObjectData.ItemObjectId}|{itemObjectData.ItemModifierId}|{itemObjectData.ItemModifierNull}";

    private static void RunOnGameThread(Action action, string context)
    {
        if (!GameThread.Instance.IsInitialized || GameThread.Instance.IsGameThread)
        {
            action();
            return;
        }

        GameThread.RunSafe(action, blocking: true, context: context);
    }

    private sealed class AcceptedTradeOffer
    {
        public int Gold { get; set; }
        public List<ItemTransfer> Items { get; } = new List<ItemTransfer>();
        public List<TroopTransfer> Troops { get; } = new List<TroopTransfer>();
        public List<Settlement> Fiefs { get; } = new List<Settlement>();
        public List<PrisonerTransfer> Prisoners { get; } = new List<PrisonerTransfer>();
        public List<Ship> Ships { get; } = new List<Ship>();
    }

    private readonly struct ItemRequest
    {
        public readonly ItemObjectData ItemObjectData;
        public readonly int Amount;

        public ItemRequest(ItemObjectData itemObjectData, int amount)
        {
            ItemObjectData = itemObjectData;
            Amount = amount;
        }
    }

    private readonly struct TroopRequest
    {
        public readonly TroopRosterElementData Data;
        public readonly int Number;
        public readonly int Xp;

        public TroopRequest(TroopRosterElementData data, int number, int xp)
        {
            Data = data;
            Number = number;
            Xp = xp;
        }
    }

    private readonly struct ItemTransfer
    {
        public readonly EquipmentElement EquipmentElement;
        public readonly int Amount;

        public ItemTransfer(EquipmentElement equipmentElement, int amount)
        {
            EquipmentElement = equipmentElement;
            Amount = amount;
        }
    }

    private readonly struct TroopTransfer
    {
        public readonly CharacterObject Character;
        public readonly int Amount;
        public readonly int WoundedNumber;
        public readonly int Xp;

        public TroopTransfer(CharacterObject character, int amount, int woundedNumber, int xp)
        {
            Character = character;
            Amount = amount;
            WoundedNumber = woundedNumber;
            Xp = xp;
        }
    }

    private readonly struct PrisonerTransfer
    {
        public readonly CharacterObject Character;
        public readonly int Amount;
        public readonly int WoundedNumber;

        public PrisonerTransfer(CharacterObject character, int amount, int woundedNumber)
        {
            Character = character;
            Amount = amount;
            WoundedNumber = woundedNumber;
        }
    }
}
