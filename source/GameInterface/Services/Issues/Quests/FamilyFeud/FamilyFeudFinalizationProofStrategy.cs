using Common.Logging;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Towns;
using Serilog;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using Quest = SandBox.Issues.FamilyFeudIssueBehavior.FamilyFeudIssueQuest;

namespace GameInterface.Services.Issues.Quests.FamilyFeud;

/// <summary>Run only the owner's branch of OnMissionEnd. Agent.Main is always null on the server.</summary>
internal sealed class FamilyFeudFinalizationProofStrategy : IFinalizationProofStrategy
{
    private static readonly ILogger Logger = LogManager.GetLogger<FamilyFeudFinalizationProofStrategy>();

    public bool TryRunBranch(QuestBase quest, byte proof)
    {
        if (quest is not Quest feud || !feud.IsOngoing) return false;
        var branch = (FamilyFeudBranch)proof;
        return branch == FamilyFeudBranch.Recruit ? Recruit(feud) : EndMission(feud, branch);
    }

    private static bool Recruit(Quest feud)
    {
        if (feud._culpritJoinedPlayerParty)
        {
            Logger.Debug("Skipping repeated culprit pickup for {quest}", feud.StringId);
            return true;
        }
        if (Hero.MainHero.PartyBelongedTo == null)
        {
            Logger.Warning("Cannot pick up the culprit for {quest}, the owner has no party", feud.StringId);
            return true;
        }

        feud.CulpritJoinedPlayersArmy();
        // OnNewCompanionAdded fires between the clan and roster writes. Finish both before cancelling.
        feud.CheckCompanionLimit();
        return true;
    }

    private static bool EndMission(Quest feud, FamilyFeudBranch branch)
    {
        if (!feud._culpritJoinedPlayerParty)
        {
            Logger.Warning("The culprit has not joined the owner of {quest}", feud.StringId);
            return true;
        }

        switch (branch)
        {
            case FamilyFeudBranch.OwnerKnockedOut:
                feud._isPlayerKnockedOutMissionFight = true;
                feud.AddLog(feud.PlayerDiedInNotableBattle);
                FailWithTownPenalty(feud);
                return true;
            case FamilyFeudBranch.CulpritDied:
            case FamilyFeudBranch.CulpritBetrayed:
                feud._isCulpritDiedInMissionFight = true;
                if (branch == FamilyFeudBranch.CulpritBetrayed)
                {
                    feud.AddLog(feud.FailQuestLogText);
                    TraitLevelingHelper.OnIssueSolvedThroughBetrayal(Hero.MainHero,
                        new[] { new Tuple<TraitObject, int>(DefaultTraits.Honor, -50) });
                    ChangeRelationAction.ApplyPlayerRelation(feud._targetNotable, 5);
                }
                else feud.AddLog(feud.CulpritDiedQuestFail);
                FailWithTownPenalty(feud);
                return true;
            case FamilyFeudBranch.Success:
                feud.AddLog(feud.SuccessQuestSolutionLogText);
                feud.ApplySuccessConsequences();
                return true;
            default:
                return false;
        }
    }

    private static void FailWithTownPenalty(Quest feud)
    {
        feud.RelationshipChangeWithQuestGiver = -10;
        var town = feud.QuestGiver.CurrentSettlement.Village.Bound.Town;
        TownProsperity.SetProsperity(town, town.Prosperity - 5f);
        town.Security -= 5f;
        feud.CompleteQuestWithFail();
    }
}
