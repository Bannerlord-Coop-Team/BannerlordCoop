using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Library;
using Quest = TaleWorlds.CampaignSystem.Issues.LandlordTrainingForRetainersIssueBehavior.LandlordTrainingForRetainersIssueQuest;

namespace GameInterface.Services.Issues.Quests.LandlordTrainingForRetainers;

internal interface ILandlordTrainingForRetainersHourlyTick
{
    // Client only. No other player's client has a started quest
    void Tick(Quest quest);
}

/// <summary>
/// Counts the borrowed troops on the owner's client every hour, for the journal, the popup and the lost troops ending.
/// </summary>
internal class LandlordTrainingForRetainersHourlyTick : ILandlordTrainingForRetainersHourlyTick
{
    public void Tick(Quest quest)
    {
        if (!quest.IsOngoing) return;

        // The server refuses a choice from a captive or a battle, and an open party screen shows changes the server does not have
        var state = Game.Current.GameStateManager.ActiveState;
        if (Hero.MainHero.IsPrisoner || state is PartyState) return;

        var party = MobileParty.MainParty;
        if (party.MapEvent != null) return;

        var veterans = party.MemberRoster.GetTroopCount(quest._questTargetChar);
        var recruits = party.MemberRoster.GetTroopCount(quest._questGivenChar);

        // A client never raises vanilla's upgrade event, so the journal follows the roster
        quest.UpdateQuestTaskStage(quest._playerStartsQuestLog, veterans);

        if (veterans + recruits == 0)
        {
            // The branch patch asks the server, which refuses this while the troops it lent are still on their way to this client
            quest.Fail();
            return;
        }

        // Time that is up also asks for the choice with recruits left, which vanilla does from the timeout
        var isChoiceDue = recruits == 0 || quest.QuestDueTime.IsPast;
        if (veterans == 0 || !isChoiceDue || InformationManager.IsAnyInquiryActive()) return;

        // The server refuses a choice without a reply, so an answered popup comes back on a later hour if the quest still runs
        if (quest._popUpOpened)
        {
            quest._popUpOpened = false;
            return;
        }

        // Hours also pass behind a mission or a screen with its own game state, where the popup would open on top
        if (state is MapState && !Campaign.Current.ConversationManager.IsConversationInProgress) quest.OpenDecisionPopUp();
    }
}
