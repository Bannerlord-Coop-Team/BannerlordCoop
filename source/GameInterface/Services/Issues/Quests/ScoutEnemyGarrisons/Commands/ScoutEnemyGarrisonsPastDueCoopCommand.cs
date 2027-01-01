#if DEBUG
using Coop.Api.Commands;
using System;
using System.Linq;
using TaleWorlds.CampaignSystem;
using Quest = TaleWorlds.CampaignSystem.Issues.ScoutEnemyGarrisonsIssueBehavior.ScoutEnemyGarrisonsQuest;

namespace GameInterface.Services.Issues.Quests.ScoutEnemyGarrisons.Commands;

/// <summary>Skews only the accepting client's journal deadline, leaving the settlement event to end the quest.</summary>
internal sealed class ScoutEnemyGarrisonsPastDueCoopCommand : ICoopCommand
{
    public string Prefix => "coop.debug.issues.scout_enemy_garrisons";
    public string Name => "past_due";
    public string Description => "Moves this client's active scouting deadline one hour into the past.";
    public CoopCommandSide Side => CoopCommandSide.Client;
    public IExpectedArgs[] ExpectedArgs { get; } = Array.Empty<IExpectedArgs>();

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (Campaign.Current == null)
            return new CoopCommandResult(false, "No active campaign.", "command_failed");

        // Only the accepting client starts the quest in its journal.
        var quest = Campaign.Current.QuestManager.Quests.OfType<Quest>().FirstOrDefault(candidate => candidate.IsOngoing);
        if (quest == null) return new CoopCommandResult(false, "No active scouting quest.", "command_failed");

        var previous = quest.QuestDueTime;
        quest.ChangeQuestDueTime(CampaignTime.HoursFromNow(-1f));
        return new CoopCommandResult(true, $"previous={previous.NumTicks} due={quest.QuestDueTime.NumTicks} past={quest.QuestDueTime.IsPast}");
    }
}
#endif
