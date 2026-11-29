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

    private readonly ILordsNeedsTutorService tutor;
    public LordsNeedsTutorFinalizationProofStrategy(ILordsNeedsTutorService tutor) => this.tutor = tutor;

    public bool TryRunBranch(QuestBase quest, byte proof)
    {
        if (quest is not Quest tutorQuest || !tutorQuest.IsOngoing || tutorQuest._startQuestLog == null) return false;
        var branch = (LordsNeedsTutorBranch)proof;
        if (branch != LordsNeedsTutorBranch.Success && branch != LordsNeedsTutorBranch.Introduction &&
            branch != LordsNeedsTutorBranch.Rejoin) return false;

        var pupil = tutorQuest._youngHero;
        if (Hero.MainHero.IsPrisoner || !pupil.IsAlive ||
            (pupil.PartyBelongedTo != MobileParty.MainParty &&
                (MobileParty.MainParty.CurrentSettlement == null || pupil.CurrentSettlement != MobileParty.MainParty.CurrentSettlement)))
        {
            Logger.Warning("The owner of {quest} is captive or away from the pupil, skipped branch {branch}", tutorQuest.StringId, branch);
            // The owner's client already marked the introduction as done, the journal puts its flags back
            tutor.SendJournal(tutorQuest);
            return true;
        }

        switch (branch)
        {
            case LordsNeedsTutorBranch.Success:
                if (!tutorQuest._firstConversationInitialized || pupil.HeroDeveloper.GetTotalSkillPoints() < tutorQuest._targetSkillGain)
                {
                    Logger.Warning("The pupil of {quest} has not finished training, skipped branch {branch}", tutorQuest.StringId, branch);
                    return true;
                }
                tutorQuest.QuestCompletedWithSuccessAfterConversation();
                return true;
            case LordsNeedsTutorBranch.Introduction:
                tutorQuest.FirstConversationEndConsequence();
                tutor.SendJournal(tutorQuest);
                return true;
            default:
                if (!tutorQuest._firstConversationInitialized || tutorQuest._questCompletedStartConversation ||
                    pupil.CompanionOf != Hero.MainHero.Clan || !tutorQuest.PupilJoinMeCondition())
                {
                    Logger.Warning("The pupil of {quest} cannot rejoin the owner, skipped branch {branch}", tutorQuest.StringId, branch);
                    return true;
                }
                MobileParty.MainParty.MemberRoster.AddToCounts(pupil.CharacterObject, 1);
                return true;
        }
    }
}
