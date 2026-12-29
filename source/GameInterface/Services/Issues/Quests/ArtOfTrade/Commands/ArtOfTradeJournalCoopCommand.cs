using Common;
using Coop.Api.Commands;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.LogEntries;
using TaleWorlds.Core;
using Quest = TaleWorlds.CampaignSystem.Issues.LandLordTheArtOfTheTradeIssueBehavior.LandLordTheArtOfTheTradeIssueQuest;

namespace GameInterface.Services.Issues.Quests.ArtOfTrade.Commands;

/// <summary>Opens the native journal on this player's The Art of the Trade, running or ended, and prints its stages.</summary>
internal sealed class ArtOfTradeJournalCoopCommand : ICoopCommand
{
    private const string TitleId = "{=96m29Eb7}";

    public string Prefix => "coop.debug.issues.art_of_trade";
    public string Name => "journal";
    public string Description => "Opens the journal on The Art of the Trade, or closes it with 'close'.";
    public CoopCommandSide Side => CoopCommandSide.Client;
    public IExpectedArgs[] ExpectedArgs { get; } =
    {
        new ExpectedArgs("action", "open|close", false),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (ModInformation.IsServer) return Failed("Run coop.debug.issues.art_of_trade.journal on a client.");
        var states = Game.Current.GameStateManager;
        if (args.Count > 0 && args[0] == "close")
        {
            if (!(states.ActiveState is QuestsState)) return Failed("The journal is not open.");
            states.PopState();
            return new CoopCommandResult(true, "ART_OF_TRADE_JOURNAL closed");
        }

        var quest = Campaign.Current.QuestManager.Quests.OfType<Quest>().FirstOrDefault(candidate => candidate.IsOngoing);
        var ended = Campaign.Current.LogEntryHistory.GetGameActionLogs((JournalLogEntry log) =>
            log.IsEnded() && log.Title?.Value?.StartsWith(TitleId) == true).LastOrDefault();
        if (quest == null && ended == null) return Failed("This player has no The Art of the Trade in the journal.");

        var journal = quest != null ? states.CreateState<QuestsState>(quest) : states.CreateState<QuestsState>(ended);
        states.PushState(journal);
        var stages = quest != null ? quest.JournalEntries.ToList() : ended.GetEntries().ToList();
        return new CoopCommandResult(true, $"ART_OF_TRADE_JOURNAL running={quest != null} " +
            string.Join(" | ", stages.Select(log => log.Range > 0 ? $"{log.TaskName} {log.CurrentProgress}/{log.Range}" : log.LogText?.ToString())));
    }

    private static CoopCommandResult Failed(string text) => new CoopCommandResult(false, text, "command_failed");
}
