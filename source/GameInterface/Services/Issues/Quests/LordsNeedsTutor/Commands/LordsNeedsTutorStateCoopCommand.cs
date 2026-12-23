using Coop.Api.Commands;
using GameInterface.Services.ObjectManager;
using Newtonsoft.Json;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Extensions;
using Issue = TaleWorlds.CampaignSystem.Issues.LordsNeedsTutorIssueBehavior.LordsNeedsTutorIssue;
using Quest = TaleWorlds.CampaignSystem.Issues.LordsNeedsTutorIssueBehavior.LordsNeedsTutorIssueQuest;

namespace GameInterface.Services.Issues.Quests.LordsNeedsTutor.Commands;

internal sealed class LordsNeedsTutorStateCoopCommand : ICoopCommand
{
    private readonly IObjectManager objectManager;

    public LordsNeedsTutorStateCoopCommand(IObjectManager objectManager)
    {
        this.objectManager = objectManager;
    }

    public string Prefix => "coop.debug.issues.lords_needs_tutor";

    public string Name => "state";

    public string Description => "Reports a giver's Lord Needs a Tutor issue and quest and where the pupil is on this machine.";

    public CoopCommandSide Side => CoopCommandSide.Both;

    public IExpectedArgs[] ExpectedArgs { get; } = {
        new ExpectedArgs("giver_id", "The id of the giver that setup printed."),
        new ExpectedArgs("pupil_id", "The id of the pupil that setup printed."),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (!objectManager.TryGetObject<Hero>(args[0], out var giver) || !objectManager.TryGetObject<Hero>(args[1], out var pupil))
        {
            return new CoopCommandResult(false, $"Hero '{args[0]}' or '{args[1]}' not found", "command_failed");
        }

        var issue = giver.Issue as Issue;
        var quest = issue?.IssueQuest as Quest;
        int? skillGain = null;
        if (quest != null)
            skillGain = pupil.HeroDeveloper.GetTotalSkillPoints() - quest._youngHeroBeginningSkillPoints;

        return new CoopCommandResult(true, "LIVE_TEST_JSON=" + JsonConvert.SerializeObject(new
        {
            issueId = issue?.StringId,
            issueState = issue?._issueState.ToString(),
            quest = quest switch { null => "none", { IsOngoing: true } => "ongoing", _ => "ended" },
            inQuestManager = quest != null && Campaign.Current.QuestManager._quests.Contains(quest),
            progress = quest?._startQuestLog?.CurrentProgress,
            skillGain,
            firstConversation = quest?._firstConversationInitialized,
            ready = quest?._questCompletedStartConversation,
            journal = quest?.JournalEntries.Select(entry => entry.LogText.ToString()).ToArray(),
            pupilClan = pupil.Clan?.StringId,
            pupilCompanionOf = pupil.CompanionOf?.StringId,
            pupilParty = pupil.PartyBelongedTo?.StringId,
            pupilFocus = Skills.All.Sum(skill => pupil.HeroDeveloper.GetFocus(skill)),
        }));
    }
}
