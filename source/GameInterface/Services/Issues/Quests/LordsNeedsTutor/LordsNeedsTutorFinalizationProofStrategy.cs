using Common.Logging;
using GameInterface.Services.Issues.Framework.Interface;
using Serilog;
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
        if (quest is not Quest tutorQuest || !tutorQuest.IsOngoing || tutorQuest._startQuestLog == null) return false;
        switch ((LordsNeedsTutorBranch)proof)
        {
            case LordsNeedsTutorBranch.Success: return RunSuccess(tutorQuest);
            case LordsNeedsTutorBranch.Introduction: return RunIntroduction(tutorQuest);
            case LordsNeedsTutorBranch.Rejoin: return RunRejoin(tutorQuest);
            default: return false;
        }
    }

    private bool RunSuccess(Quest quest)
    {
        if (!CanTalkToPupil(quest, LordsNeedsTutorBranch.Success)) return true;
        if (!quest._firstConversationInitialized || quest._youngHero.HeroDeveloper.GetTotalSkillPoints() < quest._targetSkillGain)
        {
            Logger.Warning("The pupil of {quest} has not finished training, skipped branch {branch}", quest.StringId, LordsNeedsTutorBranch.Success);
            return true;
        }
        quest.QuestCompletedWithSuccessAfterConversation();
        return true;
    }

    private bool RunIntroduction(Quest quest)
    {
        if (!CanTalkToPupil(quest, LordsNeedsTutorBranch.Introduction)) return true;
        quest.FirstConversationEndConsequence();
        progress.SendJournal(quest);
        return true;
    }

    private bool RunRejoin(Quest quest)
    {
        if (!CanTalkToPupil(quest, LordsNeedsTutorBranch.Rejoin)) return true;
        var pupil = quest._youngHero;
        if (!quest._firstConversationInitialized || quest._questCompletedStartConversation ||
            pupil.CompanionOf != Hero.MainHero.Clan || !quest.PupilJoinMeCondition())
        {
            Logger.Warning("The pupil of {quest} cannot rejoin the owner, skipped branch {branch}", quest.StringId, LordsNeedsTutorBranch.Rejoin);
            return true;
        }
        MobileParty.MainParty.MemberRoster.AddToCounts(pupil.CharacterObject, 1);
        return true;
    }

    private bool CanTalkToPupil(Quest quest, LordsNeedsTutorBranch branch)
    {
        var pupil = quest._youngHero;
        bool PupilWithOwner() => pupil.PartyBelongedTo == MobileParty.MainParty ||
            (MobileParty.MainParty.CurrentSettlement != null && pupil.CurrentSettlement == MobileParty.MainParty.CurrentSettlement);
        if (!Hero.MainHero.IsPrisoner && pupil.IsAlive && PupilWithOwner()) return true;

        Logger.Warning("The owner of {quest} is captive or away from the pupil, skipped branch {branch}", quest.StringId, branch);
        // The owner's client already marked the introduction as done, the journal puts its flags back
        progress.SendJournal(quest);
        return false;
    }
}
