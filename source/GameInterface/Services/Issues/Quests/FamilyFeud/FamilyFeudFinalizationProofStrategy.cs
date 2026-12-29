using Common.Logging;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Quests.FamilyFeud.Patches;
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
        if (branch == FamilyFeudBranch.Recruit)
        {
            if (feud._culpritJoinedPlayerParty || Hero.MainHero.PartyBelongedTo == null)
            {
                Logger.Warning("Skipping repeated pickup or missing party for {quest}", feud.StringId);
                return true;
            }

            feud.CulpritJoinedPlayersArmy();
            // OnNewCompanionAdded fires between the clan and roster writes. Finish both before cancelling.
            feud.CheckCompanionLimit();
            return true;
        }

        if (!feud._culpritJoinedPlayerParty)
        {
            Logger.Warning("The culprit has not joined the owner of {quest}", feud.StringId);
            return true;
        }

        switch (MissionResult(branch))
        {
            case FamilyFeudBranch.OwnerKnockedOut:
                feud._isPlayerKnockedOutMissionFight = true;
                feud.AddLog(feud.PlayerDiedInNotableBattle);
                break;
            case FamilyFeudBranch.CulpritDead:
                feud._isCulpritDiedInMissionFight = true;
                if ((branch & FamilyFeudBranch.Betrayed) != 0)
                {
                    feud.AddLog(feud.FailQuestLogText);
                    TraitLevelingHelper.OnIssueSolvedThroughBetrayal(Hero.MainHero,
                        new[] { new Tuple<TraitObject, int>(DefaultTraits.Honor, -50) });
                    ChangeRelationAction.ApplyPlayerRelation(feud._targetNotable, 5);
                }
                else feud.AddLog(feud.CulpritDiedQuestFail);
                break;
            case FamilyFeudBranch.Persuaded:
            case FamilyFeudBranch.NotableKnockedDown:
                feud.AddLog(feud.SuccessQuestSolutionLogText);
                feud.ApplySuccessConsequences();
                return true;
            default:
                return false;
        }

        feud.RelationshipChangeWithQuestGiver = -10;
        var town = feud.QuestGiver.CurrentSettlement.Village.Bound.Town;
        FamilyFeudProsperityPatches.SetProsperity(town, town.Prosperity - 5f);
        town.Security -= 5f;
        feud.CompleteQuestWithFail();
        return true;
    }

    internal static FamilyFeudBranch MissionResult(FamilyFeudBranch facts)
    {
        if ((facts & FamilyFeudBranch.OwnerKnockedOut) != 0) return FamilyFeudBranch.OwnerKnockedOut;
        if ((facts & FamilyFeudBranch.CulpritDead) != 0) return FamilyFeudBranch.CulpritDead;
        if ((facts & FamilyFeudBranch.Persuaded) != 0) return FamilyFeudBranch.Persuaded;
        return facts & FamilyFeudBranch.NotableKnockedDown;
    }
}
