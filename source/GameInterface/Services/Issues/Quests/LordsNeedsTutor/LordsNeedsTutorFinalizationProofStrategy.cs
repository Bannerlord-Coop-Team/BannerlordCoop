using Common.Logging;
using GameInterface.Services.Issues.Framework.Interface;
using Serilog;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using Quest = TaleWorlds.CampaignSystem.Issues.LordsNeedsTutorIssueBehavior.LordsNeedsTutorIssueQuest;

namespace GameInterface.Services.Issues.Quests.LordsNeedsTutor;

internal sealed class LordsNeedsTutorFinalizationProofStrategy : IFinalizationProofStrategy
{
    private static readonly ILogger Logger = LogManager.GetLogger<LordsNeedsTutorFinalizationProofStrategy>();

    private readonly ILordsNeedsTutorProgress progress;
    public LordsNeedsTutorFinalizationProofStrategy(ILordsNeedsTutorProgress progress) => this.progress = progress;

    public bool TryRunBranch(QuestBase quest, byte proof)
    {
        if (quest is not Quest tutorQuest) return false;
        var branch = (LordsNeedsTutorBranch)proof;
        Action<Quest> runBranch = branch switch
        {
            LordsNeedsTutorBranch.Success => RunSuccess,
            LordsNeedsTutorBranch.Introduction => RunIntroduction,
            LordsNeedsTutorBranch.Rejoin => RunRejoin,
            _ => null,
        };
        if (runBranch == null) return false;
        if (!tutorQuest.IsOngoing || tutorQuest._startQuestLog == null)
        {
            Logger.Warning("Tutor quest {QuestId} is not running, skipped branch {Branch} (ongoing: {IsOngoing}, accepted: {IsAccepted})",
                tutorQuest.StringId, branch, tutorQuest.IsOngoing, tutorQuest._startQuestLog != null);
            return true;
        }

        runBranch(tutorQuest);
        return true;
    }

    private void RunSuccess(Quest quest)
    {
        if (!CanTalkToPupil(quest, LordsNeedsTutorBranch.Success)) return;
        if (!quest._firstConversationInitialized || !quest._questCompletedStartConversation)
        {
            Logger.Warning("The pupil of {quest} has not finished training, skipped branch {branch}", quest.StringId, LordsNeedsTutorBranch.Success);
            return;
        }
        quest.QuestCompletedWithSuccessAfterConversation();
    }

    private void RunIntroduction(Quest quest)
    {
        if (CanTalkToPupil(quest, LordsNeedsTutorBranch.Introduction)) quest.FirstConversationEndConsequence();
        // The owner's client already marked the introduction as done, so send back the confirmed flags even on refusal
        progress.SendJournal(quest);
    }

    private void RunRejoin(Quest quest)
    {
        if (!CanTalkToPupil(quest, LordsNeedsTutorBranch.Rejoin)) return;
        var pupil = quest._youngHero;
        var canRejoin = quest._firstConversationInitialized && !quest._questCompletedStartConversation &&
            pupil.CompanionOf == Hero.MainHero.Clan && quest.PupilJoinMeCondition();
        if (!canRejoin)
        {
            Logger.Warning("The pupil of {quest} cannot rejoin the owner, skipped branch {branch}", quest.StringId, LordsNeedsTutorBranch.Rejoin);
            return;
        }
        MobileParty.MainParty.MemberRoster.AddToCounts(pupil.CharacterObject, 1);
    }

    private bool CanTalkToPupil(Quest quest, LordsNeedsTutorBranch branch)
    {
        var pupil = quest._youngHero;
        bool PupilWithOwner() => pupil.PartyBelongedTo == MobileParty.MainParty ||
            (MobileParty.MainParty.CurrentSettlement != null && pupil.CurrentSettlement == MobileParty.MainParty.CurrentSettlement);
        if (!Hero.MainHero.IsPrisoner && pupil.IsAlive && PupilWithOwner()) return true;

        Logger.Warning("The owner of {quest} is captive or away from the pupil, skipped branch {branch}", quest.StringId, branch);
        return false;
    }
}
