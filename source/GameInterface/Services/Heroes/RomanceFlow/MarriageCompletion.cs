using Common.Logging;
using Coop.Api.Messaging;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.Heroes.Messages.RomanceFlow;
using Serilog;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using Romance = TaleWorlds.CampaignSystem.Romance;

namespace GameInterface.Services.Heroes.RomanceFlow;

/// <summary>Checks a marriage before the offer changes hands and finishes interrupted marriages.</summary>
internal interface IMarriageCompletion
{
    bool CanMarry(Hero first, Hero second, out Clan clan);
    bool Finish(Hero first, Hero second, Clan clan, MobileParty previousLordParty);
    bool TryRepair(Hero first, Hero second, out string reason);
    bool IsComplete(Hero first, Hero second);
}

/// <summary>Checks the marriage destination and resumes the clan and romance steps after an interruption.</summary>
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

    public bool CanMarry(Hero first, Hero second, out Clan clan)
    {
        clan = null;
        if (first.Spouse != null || second.Spouse != null) return false;
        var reason = GetClanChangeError(first, second, out clan, repair: false);
        if (reason == null) return true;

        Logger.Warning("Cannot marry {First} and {Second}: {Reason}", first.StringId, second.StringId, reason);
        return false;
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
        reason = GetClanChangeError(first, second, out var clan, repair: true);
        if (reason != null) return false;

        if (Finish(first, second, clan, null)) return true;
        reason = "The clan transfer could not be completed. Check the campaign log.";
        return false;
    }

    private string GetClanChangeError(Hero first, Hero second, out Clan clan, bool repair)
    {
        clan = null;
        if (first.Clan == null || second.Clan == null) return "Both heroes need a clan.";
        if (Romance.RomanticStateList == null) return "The campaign romance states are unavailable.";

        clan = GetMarriageClan(first, second);
        if (clan == null) return "The marriage model could not choose a clan.";
        if (clan != first.Clan && clan != second.Clan) return "The marriage model did not select either hero's clan.";
        if (first.Clan == second.Clan) return null;

        var moving = first.Clan == clan ? second : first;
        if (moving.CompanionOf != null) return "The departing hero's companion clan hides their original clan.";
        if (moving.IsPlayerHero()) return "The marriage would remove a player from their clan and party.";
        if (moving.GovernorOf != null && moving.GovernorOf.Governor != moving)
            return "The departing hero's town lists a different governor.";
        var party = moving.PartyBelongedTo;
        if (!repair)
        {
            if (party != null && !party.MemberRoster.Contains(moving.CharacterObject))
                return "The departing hero is missing from their party roster.";
            return null;
        }

        if (party?.Army != null) return "The departing hero's party is in an army. Wait until it leaves the army.";
        if (party?.MapEvent != null) return "The departing hero's party is in a map event. Wait until it ends.";
        if (moving.Clan.Leader != moving) return null;

        const string reason = "The departing hero leads their clan.";
        if (GetMarriageClan(second, first) != moving.Clan) return reason;
        return clan.Leader == first || clan.Leader == second
            ? reason + " Swapping the hero order would move the other clan leader."
            : reason + " Swap the hero order to keep this leader in place.";
    }

    private Clan GetMarriageClan(Hero first, Hero second)
    {
        try
        {
            return Campaign.Current.Models.MarriageModel.GetClanAfterMarriage(first, second);
        }
        catch (Exception exception)
        {
            Logger.Error(exception, "Unable to select the marriage clan for {First} and {Second}", first.StringId, second.StringId);
            return null;
        }
    }

    public bool Finish(Hero first, Hero second, Clan clan, MobileParty previousLordParty)
    {
        var staying = first.Clan == clan ? first : second;
        var moving = staying == first ? second : first;
        if (moving.Clan != clan && !TryMove(moving, clan, previousLordParty)) return false;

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

    private bool TryMove(Hero moving, Clan clan, MobileParty previousLordParty)
    {
        var party = moving.PartyBelongedTo ?? previousLordParty;
        // Clearing a lord party's leader leaves its owner in place, even in a save interrupted mid-removal.
        if (party?.IsLordParty == true &&
            (party.LeaderHero == moving || (party.LeaderHero == null && party.LordPartyComponent.Owner == moving)))
            previousLordParty = party;

        for (int attempt = 0; attempt < 2 && moving.Clan != clan; attempt++)
        {
            try
            {
                // RemoveTroop deletes the entry before OnHeroRemoved can throw while clearing the party leader.
                var current = moving.PartyBelongedTo;
                if (current != null && !current.MemberRoster.Contains(moving.CharacterObject))
                {
                    current.OnHeroRemoved(moving);
                    current.Party.OnRosterSizeChanged(current.MemberRoster);
                    current.MemberRoster.UpdateVersion();
                }
                if (party != null && moving.PartyBelongedTo == null)
                {
                    if (!moving.IsFugitive) MakeHeroFugitiveAction.Apply(moving);
                    if (previousLordParty?.IsActive == true && previousLordParty.LeaderHero == null)
                        DisbandPartyAction.StartDisband(previousLordParty);
                }
                MarriageAction.HandleClanChangeAfterMarriageForHero(moving, clan);
            }
            catch (Exception exception)
            {
                Logger.Error(exception, "Interrupted marriage clan change for {Hero}", moving.StringId);
            }
        }

        return moving.Clan == clan;
    }
}
