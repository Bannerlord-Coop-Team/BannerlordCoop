using Common.Logging;
using GameInterface.Services.Issues.Framework.Interface;
using Serilog;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.ObjectSystem;
using Quest = TaleWorlds.CampaignSystem.Issues.LandlordTrainingForRetainersIssueBehavior.LandlordTrainingForRetainersIssueQuest;

namespace GameInterface.Services.Issues.Quests.LandlordTrainingForRetainers;

/// <summary>
/// Decides from the server's own count of the borrowed troops whether the owner's choice or a timeout may end the quest.
/// </summary>
internal class LandlordTrainingForRetainersFinalizationProofStrategy : IFinalizationProofStrategy, IOwnerPartyRequiredFinalizationProofStrategy
{
    private static readonly ILogger Logger = LogManager.GetLogger<LandlordTrainingForRetainersFinalizationProofStrategy>();

    public bool TryRunBranch(QuestBase quest, byte proof)
    {
        var branch = (LandlordTrainingForRetainersBranch)proof;
        if (!(quest is Quest trainingQuest) || !Enum.IsDefined(typeof(LandlordTrainingForRetainersBranch), branch))
        {
            return false;
        }

        SetTroopTypes(trainingQuest);

        if (!CanRun(trainingQuest, branch))
        {
            return true;
        }

        switch (branch)
        {
            case LandlordTrainingForRetainersBranch.TroopsSentBack:
                trainingQuest.CompleteQuestSuccessfully();
                break;
            case LandlordTrainingForRetainersBranch.TroopsKept:
                trainingQuest.EpicFail();
                break;
            case LandlordTrainingForRetainersBranch.TroopsLost:
                trainingQuest.Fail();
                break;
        }

        return true;
    }

    // The server's quest never ran QuestAcceptedConsequences, so the troop types vanilla's endings read are still null
    public void SetTroopTypes(Quest quest)
    {
        quest._questGivenChar = MBObjectManager.Instance.GetObject<CharacterObject>(LandlordTrainingForRetainersTroopIds.Recruit);
        quest._questTargetChar = MBObjectManager.Instance.GetObject<CharacterObject>(LandlordTrainingForRetainersTroopIds.Veteran);
    }

    // Vanilla waits for a veteran the owner can still send back. A battle holds it too, because a timeout takes the
    // borrowed troops out of the fighting party
    public bool HoldsTimeout(Quest quest)
    {
        SetTroopTypes(quest);

        var party = MobileParty.MainParty;
        var inBattle = party.MapEvent != null;
        var veterans = party.MemberRoster.GetTroopCount(quest._questTargetChar);
        if (!inBattle && veterans == 0)
        {
            return false;
        }

        Logger.Debug("Time is up for {quest}, but it stays open: veterans {veterans}, owner in a battle {inBattle}", quest.StringId, veterans, inBattle);
        return true;
    }

    private static bool CanRun(Quest quest, LandlordTrainingForRetainersBranch branch)
    {
        if (!quest.IsOngoing)
        {
            Logger.Warning("{quest} is no longer running, so {branch} is refused", quest.StringId, branch);
            return false;
        }

        var party = MobileParty.MainParty;
        if (party.MapEvent != null)
        {
            Logger.Warning("The owner of {quest} is in a battle, so {branch} is refused", quest.StringId, branch);
            return false;
        }

        var veterans = party.MemberRoster.GetTroopCount(quest._questTargetChar);
        var recruits = party.MemberRoster.GetTroopCount(quest._questGivenChar);

        if (branch == LandlordTrainingForRetainersBranch.TroopsLost)
        {
            if (veterans + recruits > 0)
            {
                Logger.Warning("The owner of {quest} still has borrowed troops, so {branch} is refused", quest.StringId, branch);
                return false;
            }

            return true;
        }

        // Vanilla only offers these two choices with a veteran, and without one its send back takes the recruits and leaves the quest running
        if (veterans == 0)
        {
            Logger.Warning("The owner of {quest} has no veterans, so {branch} is refused", quest.StringId, branch);
            return false;
        }

        return true;
    }
}
