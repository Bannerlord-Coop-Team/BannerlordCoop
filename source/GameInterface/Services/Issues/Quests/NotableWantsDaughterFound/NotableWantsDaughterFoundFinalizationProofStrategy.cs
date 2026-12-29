using Common.Logging;
using GameInterface.Services.Issues.Framework.Interface;
using Serilog;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using Branch = GameInterface.Services.Issues.Quests.NotableWantsDaughterFound.NotableWantsDaughterFoundBranch;
using Quest = SandBox.Issues.NotableWantsDaughterFoundIssueBehavior.NotableWantsDaughterFoundIssueQuest;

namespace GameInterface.Services.Issues.Quests.NotableWantsDaughterFound;

/// <summary>Run the owner's result without opening a mission on the server.</summary>
internal sealed class NotableWantsDaughterFoundFinalizationProofStrategy : IFinalizationProofStrategy
{
    private static readonly ILogger Logger = LogManager.GetLogger<NotableWantsDaughterFoundFinalizationProofStrategy>();

    public bool TryRunBranch(QuestBase quest, byte proof)
    {
        if (quest is not Quest search || !search.IsOngoing) return false;

        switch ((Branch)proof)
        {
            case Branch.WonFight:
                // The trait cost is due before the daughter answers, even if the player leaves the scene.
                if (search._didPlayerBeatRouge) return true;
                search._didPlayerBeatRouge = true;
                TraitLevelingHelper.OnHostileAction(-50);
                break;
            case Branch.LetGo:
                search.CompleteQuestWithFail(search.FailQuestLogText);
                break;
            case Branch.LostFight:
                ChangeRelationAction.ApplyRelationChangeBetweenHeroes(Hero.MainHero, search._daughterHero, -5);
                search.CompleteQuestWithFail(search.PlayerDefeatedByRogueLogText);
                break;
            case Branch.Captured:
            case Branch.Persuaded:
            case Branch.RescuedAfterRaid:
                if ((Branch)proof == Branch.Captured && !search._didPlayerBeatRouge)
                {
                    Logger.Warning("The fight for {quest} has not been won", search.StringId);
                    return true;
                }
                search.ApplyDeliverySuccessConsequences();
                // The framework snapshots the journal before the issue detaches.
                search.AddLog(search.SuccessQuestLogText);
                search.CompleteQuestWithSuccess();
                break;
            default:
                return false;
        }
        return true;
    }
}
