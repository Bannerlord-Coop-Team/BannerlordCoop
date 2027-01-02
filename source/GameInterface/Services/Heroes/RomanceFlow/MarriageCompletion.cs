using Coop.Api.Messaging;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.Heroes.Messages.RomanceFlow;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using Romance = TaleWorlds.CampaignSystem.Romance;

namespace GameInterface.Services.Heroes.RomanceFlow;

/// <summary>Finishes an interrupted wedding or repairs an existing pair of spouses.</summary>
internal interface IMarriageCompletion
{
    void Finish(Hero first, Hero second);
    bool TryRepair(Hero first, Hero second, out string reason);
}

/// <summary>Completes the clan and romance changes without replaying the wedding or payment.</summary>
internal sealed class MarriageCompletion : IMarriageCompletion
{
    private readonly IMessageBroker messageBroker;

    public MarriageCompletion(IMessageBroker messageBroker)
    {
        this.messageBroker = messageBroker;
    }

    public void Finish(Hero first, Hero second)
    {
        // A listener can throw after Marriage was set but before the romance snapshot was sent.
        if (first.Clan == second.Clan && Romance.GetRomanticLevel(first, second) == Romance.RomanceLevelEnum.Marriage)
        {
            messageBroker.Publish(this, new RomanceStatesChanged());
            return;
        }

        var clan = Campaign.Current.Models.MarriageModel.GetClanAfterMarriage(first, second);
        Finish(first, second, clan);
    }

    public bool TryRepair(Hero first, Hero second, out string reason)
    {
        reason = GetRepairError(first, second, out var clan);
        if (reason != null) return false;

        Finish(first, second, clan);
        return true;
    }

    private string GetRepairError(Hero first, Hero second, out Clan clan)
    {
        clan = null;
        if (first == second || !first.IsAlive || !second.IsAlive || first.Spouse != second || second.Spouse != first)
            return "Both heroes must be alive and married to each other.";
        if (first.Clan == second.Clan && Romance.GetRomanticLevel(first, second) == Romance.RomanceLevelEnum.Marriage)
            return "The marriage is already complete.";

        clan = Campaign.Current.Models.MarriageModel.GetClanAfterMarriage(first, second);
        if (clan == null) return "The marriage model could not choose a clan.";

        foreach (var hero in new[] { first, second })
        {
            if (hero.Clan == clan) continue;
            if (hero.IsPlayerHero()) return "The marriage would remove a player from their clan and party.";
            if (hero.IsClanLeader) return "The departing hero leads their clan.";
            if (hero.PartyBelongedTo?.Army != null || hero.PartyBelongedTo?.MapEvent != null)
                return "The departing hero's party is in an army or a map event.";
        }

        return null;
    }

    private void Finish(Hero first, Hero second, Clan clan)
    {
        if (first.Clan != clan) MarriageAction.HandleClanChangeAfterMarriageForHero(first, clan);
        if (second.Clan != clan) MarriageAction.HandleClanChangeAfterMarriageForHero(second, clan);

        Romance.EndAllCourtships(first);
        Romance.EndAllCourtships(second);
        Romance.SetRomanticState(first, second, Romance.RomanceLevelEnum.Marriage);
        messageBroker.Publish(this, new RomanceStatesChanged());
    }
}
