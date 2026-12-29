using GameInterface.Services.Issues.Framework.Interface;
using TaleWorlds.CampaignSystem;
using Quest = SandBox.Issues.TheSpyPartyIssueQuestBehavior.TheSpyPartyIssueQuest;

namespace GameInterface.Services.Issues.Quests.TheSpyParty;

/// <summary>Only the owner's arena knows who fought and who won.</summary>
internal enum TheSpyPartyBranch : byte
{
    KilledSpy,
    KilledInnocent,
    LostToSpy,
    LostToInnocent,
}

/// <summary>Apply the branch selected by the owner's town menu, even if their party has moved since.</summary>
internal sealed class TheSpyPartyFinalizationProofStrategy : IFinalizationProofStrategy
{
    public bool TryRunBranch(QuestBase quest, byte proof)
    {
        if (quest is not Quest spy) return false;
        if (!spy.IsOngoing) return true;

        switch ((TheSpyPartyBranch)proof)
        {
            case TheSpyPartyBranch.KilledSpy:
                spy.PlayerFoundTheSpyAndKilledHim();
                break;
            case TheSpyPartyBranch.KilledInnocent:
                spy.PlayerCouldNotFoundTheSpyAndKilledAnotherSuspect();
                break;
            case TheSpyPartyBranch.LostToSpy:
                spy.PlayerFoundTheSpyButLostTheFight();
                break;
            case TheSpyPartyBranch.LostToInnocent:
                spy.PlayerCouldNotFoundTheSpyAndLostTheFight();
                break;
            default:
                return false;
        }
        return true;
    }
}
