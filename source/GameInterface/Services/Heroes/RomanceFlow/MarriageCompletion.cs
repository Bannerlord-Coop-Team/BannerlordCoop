using Common.Logging;
using Coop.Api.Messaging;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.Heroes.Messages.RomanceFlow;
using Serilog;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using Romance = TaleWorlds.CampaignSystem.Romance;

namespace GameInterface.Services.Heroes.RomanceFlow;

/// <summary>Checks a marriage before the offer changes hands and finishes interrupted marriages.</summary>
internal interface IMarriageCompletion
{
    bool TryPrepare(Hero first, Hero second, out Action marry, bool showNotification = true);
    bool TryRepair(Hero first, Hero second, out string reason);
    bool IsComplete(Hero first, Hero second);
}

/// <summary>Keeps the clan selected before either spouse, party or barter term changes.</summary>
internal sealed class MarriageCompletion : IMarriageCompletion
{
    private static readonly ILogger Logger = LogManager.GetLogger<MarriageCompletion>();
    private readonly IMessageBroker messageBroker;

    public MarriageCompletion(IMessageBroker messageBroker)
    {
        this.messageBroker = messageBroker;
    }

    public bool IsComplete(Hero first, Hero second) =>
        first.Spouse == second && second.Spouse == first &&
        first.Clan != null && first.Clan == second.Clan &&
        Romance.GetRomanticLevel(first, second) == Romance.RomanceLevelEnum.Marriage;

    public bool TryPrepare(Hero first, Hero second, out Action marry, bool showNotification = true)
    {
        marry = null;
        if (first.Spouse != null || second.Spouse != null ||
            !Campaign.Current.Models.MarriageModel.IsCoupleSuitableForMarriage(first, second)) return false;

        if (!TryGetClan(first, second, out var clan, out var reason))
        {
            Logger.Warning("Cannot marry {First} and {Second}: {Reason}", first.StringId, second.StringId, reason);
            return false;
        }

        marry = () => Apply(first, second, clan, showNotification);
        return true;
    }

    public bool TryRepair(Hero first, Hero second, out string reason)
    {
        if (first == second || !first.IsAlive || !second.IsAlive || first.Spouse != second || second.Spouse != first)
        {
            reason = "Both heroes must be alive and married to each other.";
            return false;
        }
        if (IsComplete(first, second))
        {
            reason = "The marriage is already complete.";
            return false;
        }
        if (!TryGetClan(first, second, out var clan, out reason)) return false;

        if (Finish(first, second, clan)) return true;
        reason = "The clan transfer could not be completed. Check the campaign log.";
        return false;
    }

    private bool TryGetClan(Hero first, Hero second, out Clan clan, out string reason)
    {
        clan = null;
        if (first.Clan == null || second.Clan == null || first.CompanionOf != null || second.CompanionOf != null)
        {
            reason = "Both heroes need a clan of their own. A companion's clan hides their original clan.";
            return false;
        }

        if (Romance.RomanticStateList == null)
        {
            reason = "The campaign romance states are unavailable.";
            return false;
        }

        try
        {
            clan = Campaign.Current.Models.MarriageModel.GetClanAfterMarriage(first, second);
        }
        catch (Exception exception)
        {
            Logger.Error(exception, "Unable to select the marriage clan for {First} and {Second}", first.StringId, second.StringId);
            reason = "The marriage model could not choose a clan.";
            return false;
        }
        if (clan != first.Clan && clan != second.Clan)
        {
            reason = "The marriage model did not select either hero's clan.";
            return false;
        }

        var moving = first.Clan == clan ? second : first;
        if (moving.Clan != clan)
        {
            if (moving.IsPlayerHero())
            {
                reason = "The marriage would remove a player from their clan and party.";
                return false;
            }
            if (moving.GovernorOf != null && moving.GovernorOf.Governor != moving)
            {
                reason = "The departing hero's town lists a different governor.";
                return false;
            }
            if (moving.PartyBelongedTo != null && !moving.PartyBelongedTo.MemberRoster.Contains(moving.CharacterObject))
            {
                reason = "The departing hero is missing from their party roster.";
                return false;
            }
        }

        reason = null;
        return true;
    }

    private void Apply(Hero first, Hero second, Clan clan, bool showNotification)
    {
        // Spouse sets the reciprocal link. Never replay relations or notifications on recovery.
        try
        {
            first.Spouse = second;
            var increase = Campaign.Current.Models.MarriageModel.GetEffectiveRelationIncrease(first, second);
            ChangeRelationAction.ApplyRelationChangeBetweenHeroes(first, second, increase, showQuickNotification: false);
        }
        catch (Exception exception) when (first.Spouse == second && second.Spouse == first)
        {
            Logger.Error(exception, "Interrupted marriage relation change for {First} and {Second}", first.StringId, second.StringId);
        }

        try
        {
            if (first.Clan == clan)
                CampaignEventDispatcher.Instance.OnBeforeHeroesMarried(first, second, showNotification);
            else
                CampaignEventDispatcher.Instance.OnBeforeHeroesMarried(second, first, showNotification);
        }
        catch (Exception exception)
        {
            Logger.Error(exception, "Finishing marriage of {First} and {Second} after an interrupted callback", first.StringId, second.StringId);
        }

        if (!Finish(first, second, clan))
            first.Spouse = null;
    }

    private bool Finish(Hero first, Hero second, Clan clan)
    {
        var staying = first.Clan == clan ? first : second;
        var moving = staying == first ? second : first;
        if (moving.Clan != clan && !TryMove(moving, clan)) return false;

        // GetRomanticState skips null save entries, but EndAllCourtships dereferences them.
        Romance.RomanticStateList.RemoveAll(state => state == null);
        Romance.EndAllCourtships(staying);
        Romance.EndAllCourtships(moving);
        try
        {
            ChangeRomanticStateAction.Apply(staying, moving, Romance.RomanceLevelEnum.Marriage);
            if (IsComplete(first, second)) return true;
        }
        catch (Exception exception)
        {
            Logger.Error(exception, "Interrupted marriage notification for {First} and {Second}", first.StringId, second.StringId);
        }

        // The action writes before notifying listeners. A throw skips the sync postfix.
        Romance.SetRomanticState(staying, moving, Romance.RomanceLevelEnum.Marriage);
        messageBroker.Publish(this, new RomanceStatesChanged());
        return IsComplete(first, second);
    }

    private bool TryMove(Hero moving, Clan clan)
    {
        var oldParty = moving.PartyBelongedTo;
        var ledLordParty = oldParty?.LeaderHero == moving && oldParty.IsLordParty;
        try
        {
            MarriageAction.HandleClanChangeAfterMarriageForHero(moving, clan);
        }
        catch (Exception exception)
        {
            Logger.Error(exception, "Interrupted marriage clan change for {Hero}", moving.StringId);
            if (moving.Clan == clan) return true;

            // The vanilla helper skips roles already removed. A detached lord's party is no longer reachable through the hero.
            try
            {
                if (ledLordParty && moving.PartyBelongedTo == null && oldParty.IsActive && oldParty.LeaderHero == null)
                    DisbandPartyAction.StartDisband(oldParty);
                MarriageAction.HandleClanChangeAfterMarriageForHero(moving, clan);
            }
            catch (Exception retryException)
            {
                Logger.Error(retryException, "Could not finish marriage clan change for {Hero}", moving.StringId);
            }
        }

        return moving.Clan == clan;
    }
}
