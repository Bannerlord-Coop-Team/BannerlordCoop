using GameInterface.Localization;
using GameInterface.Services.Kingdoms.Data;
using System;
using System.Collections.Generic;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Election;
using TaleWorlds.CampaignSystem.ViewModelCollection.KingdomManagement.Decisions.ItemTypes;
using TaleWorlds.Localization;

namespace GameInterface.Services.Kingdoms
{
    public class KingdomDecisionWaitingFeedback
    {
        public string Header { get; }
        public IReadOnlyList<string> Columns { get; }

        public KingdomDecisionWaitingFeedback(string header, IReadOnlyList<string> columns)
        {
            Header = header ?? string.Empty;
            Columns = columns ?? Array.Empty<string>();
        }
    }

    public interface IKingdomDecisionRoundPresentation
    {
        void ApplyChooserRole(DecisionItemBaseVM decisionItem);
        string GetBallotTitle(DecisionItemBaseVM decisionItem);
        string FormatTitle(string baseTitle, int? remainingSeconds);
        KingdomDecisionWaitingFeedback FormatWaitingFeedback(
            bool hasSubmitted,
            IReadOnlyList<KingdomDecisionRoundClanStatusData> waitingClans);
    }

    internal class KingdomDecisionRoundPresentation : IKingdomDecisionRoundPresentation
    {
        internal const int ColumnCount = 4;

        public void ApplyChooserRole(DecisionItemBaseVM decisionItem)
        {
            var election = decisionItem.KingdomDecisionMaker;
            bool isChooser = election._chooser == Clan.PlayerClan;

            // Stage 0 lets a clan spend influence on support. Stage 1 lets the ruler choose the outcome.
            decisionItem.CurrentStageIndex = isChooser ? 1 : 0;
            decisionItem.IsPlayerSupporter = !isChooser;
            foreach (var option in decisionItem.DecisionOptionsList)
            {
                option.IsPlayerSupporter = !isChooser;
            }

            decisionItem.TitleText = GetBallotTitle(decisionItem);
            decisionItem.DescriptionText = isChooser
                ? election._decision.GetChooseDescription().ToString()
                : election._decision.GetSupportDescription().ToString();
        }

        public string GetBallotTitle(DecisionItemBaseVM decisionItem)
        {
            KingdomElection election = decisionItem.KingdomDecisionMaker;
            KingdomDecision decision = election?._decision;
            if (decision == null) return decisionItem.TitleText;

            string baseTitle = election._chooser == Clan.PlayerClan
                ? decision.GetChooseTitle()?.ToString()
                : decision.GetSupportTitle()?.ToString();
            return baseTitle ?? string.Empty;
        }

        public string FormatTitle(string baseTitle, int? remainingSeconds)
        {
            string title = baseTitle ?? string.Empty;
            if (!remainingSeconds.HasValue) return title;
            if (string.IsNullOrWhiteSpace(title))
            {
                return new TextObject("{=str_coop_kingdom_voting_ends_in}Voting ends in {SECONDS}s")
                    .SetTextVariable("SECONDS", remainingSeconds.Value)
                    .ToString();
            }

            return new TextObject("{=str_coop_kingdom_voting_title}{TITLE}. (Voting ends in {SECONDS}s)")
                .SetTextVariable("TITLE", title.TrimEnd('.'))
                .SetTextVariable("SECONDS", remainingSeconds.Value)
                .ToString();
        }

        public KingdomDecisionWaitingFeedback FormatWaitingFeedback(
            bool hasSubmitted,
            IReadOnlyList<KingdomDecisionRoundClanStatusData> waitingClans)
        {
            if (waitingClans == null || waitingClans.Count == 0)
            {
                var allVotesReceived = new TextObject("{=str_coop_kingdom_all_votes_received}All votes received. Resolving...");
                return new KingdomDecisionWaitingFeedback(
                    FormatHeader(hasSubmitted, allVotesReceived),
                    CreateEmptyColumns());
            }

            var names = new List<string>(waitingClans.Count);
            foreach (KingdomDecisionRoundClanStatusData clan in waitingClans)
            {
                if (clan == null) continue;
                names.Add(FormatWaitingClan(clan));
            }

            var waitingForPlayers = new TextObject("{=str_coop_kingdom_waiting_for_remaining_players}Waiting for remaining players:");
            return new KingdomDecisionWaitingFeedback(
                FormatHeader(hasSubmitted, waitingForPlayers),
                SplitIntoColumns(names));
        }

        private static string FormatHeader(bool hasSubmitted, TextObject status)
        {
            if (!hasSubmitted) return status.ToString();

            return new TextObject("{=str_coop_kingdom_vote_submitted_status}Vote submitted. {STATUS}")
                .SetTextVariable("STATUS", status)
                .ToString();
        }

        internal static string FormatWaitingClan(KingdomDecisionRoundClanStatusData clan)
        {
            bool namesMatchClan = string.Equals(clan.PlayerNames, clan.ClanName, StringComparison.OrdinalIgnoreCase);
            if (namesMatchClan && clan.IsConnected) return clan.PlayerNames;

            TextObject label;
            if (namesMatchClan)
            {
                label = new TextObject("{=str_coop_kingdom_waiting_disconnected}{PLAYERS} (disconnected)");
            }
            else if (clan.IsConnected)
            {
                label = new TextObject("{=str_coop_kingdom_waiting_clan}{PLAYERS} ({CLAN})");
            }
            else
            {
                label = new TextObject("{=str_coop_kingdom_waiting_clan_disconnected}{PLAYERS} ({CLAN}, disconnected)");
            }

            return label
                .SetTextVariable("PLAYERS", LiteralText.From(clan.PlayerNames))
                .SetTextVariable("CLAN", LiteralText.From(clan.ClanName))
                .ToString();
        }

        internal static IReadOnlyList<string> SplitIntoColumns(IReadOnlyList<string> names)
        {
            var columns = new string[ColumnCount];
            if (names == null || names.Count == 0)
            {
                return CreateEmptyColumns();
            }

            int columnSize = (names.Count + ColumnCount - 1) / ColumnCount;
            for (int column = 0; column < ColumnCount; column++)
            {
                int start = column * columnSize;
                if (start >= names.Count)
                {
                    columns[column] = string.Empty;
                    continue;
                }

                int end = Math.Min(start + columnSize, names.Count);
                var builder = new StringBuilder();
                for (int i = start; i < end; i++)
                {
                    if (builder.Length > 0) builder.Append('\n');
                    builder.Append(names[i]);
                }

                columns[column] = builder.ToString();
            }

            return columns;
        }

        private static IReadOnlyList<string> CreateEmptyColumns()
        {
            return new[] { string.Empty, string.Empty, string.Empty, string.Empty };
        }
    }
}
