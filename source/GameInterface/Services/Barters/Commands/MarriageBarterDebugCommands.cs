#if DEBUG
using Coop.Api.Commands;
using GameInterface.Services.Barters.Patches;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Utils.Commands;
using System;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.BarterSystem;
using TaleWorlds.CampaignSystem.BarterSystem.Barterables;
using TaleWorlds.CampaignSystem.Party;
using Romance = TaleWorlds.CampaignSystem.Romance;

namespace GameInterface.Services.Barters.Commands;

/// <summary>Drives the marriage offer in the current conversation and inspects replicated hero state.</summary>
internal static class MarriageBarterDebugCommands
{
    private const string CommandNamespace = "coop.debug.romance";

    /// <summary>Opens a proposal in the current conversation so the server can authorize it before submission.</summary>
    public sealed class MarriageBarterOpenCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        public MarriageBarterOpenCoopCommand(ICommandObjectResolver resolver) => this.resolver = resolver;

        public string Prefix => CommandNamespace;
        public string Name => "barter_open";
        public string Description => "Opens the marriage barter with the clan leader in the current conversation.";
        public CoopCommandSide Side => CoopCommandSide.Client;
        public IExpectedArgs[] ExpectedArgs { get; } =
        {
            new ExpectedArgs("proposed_to", "Hero being proposed to, by name or id."),
            new ExpectedArgs("proposer", "Proposing hero, by name or id."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            const string leaderRequired = "Start a conversation with the other clan's leader on the owner client.";
            if (Campaign.Current?.ConversationManager?.IsConversationInProgress != true ||
                Hero.MainHero?.IsControlledByThisInstance() != true || Hero.OneToOneConversationHero == null)
                return CoopCommandResult.Fail(leaderRequired);
            if (MarriageBarterPatch.AuthorizedBarter != null)
                return CoopCommandResult.Fail("A marriage barter is already open.");
            if (!resolver.TryResolveHero(args[0], out var proposed, out var error) ||
                !resolver.TryResolveHero(args[1], out var proposer, out error))
                return CoopCommandResult.Fail(error);

            var other = Hero.OneToOneConversationHero;
            if (other.Clan?.Leader != other)
                return CoopCommandResult.Fail(leaderRequired);

            bool playerClanProposes = proposer.Clan == Hero.MainHero.Clan && proposed.Clan == other.Clan;
            bool otherClanProposes = proposer.Clan == other.Clan && proposed.Clan == Hero.MainHero.Clan;
            if (proposed.Clan == proposer.Clan || (!playerClanProposes && !otherClanProposes))
                return CoopCommandResult.Fail("Choose one hero from each negotiating clan.");

            // Same rule as MarriageBarterHandler: only the player's own courtship earns the discount.
            int discount = 0;
            if (proposed == Hero.MainHero || proposer == Hero.MainHero)
                discount = (int)(Romance.GetRomanticState(proposed, proposer)?.ScoreFromPersuasion ?? 0f);

            var pair = Tuple.Create(proposed, proposer);
            BarterManager.Instance.StartBarterOffer(Hero.MainHero, other, PartyBase.MainParty, other.PartyBelongedTo?.Party,
                beneficiaryOfOtherHero: null,
                InitContext: (term, data, _) => BarterManager.Instance.InitializeMarriageBarterContext(term, data, pair),
                persuasionCostReduction: discount,
                isAIBarter: false,
                defaultBarterables: new[] { new MarriageBarterable(Hero.MainHero, PartyBase.MainParty, proposed, proposer) });
            return MarriageBarterPatch.AuthorizedBarter == null
                ? CoopCommandResult.Fail("Marriage barter authorization was not requested.")
                : CoopCommandResult.Ok("Authorization requested.");
        }
    }

    /// <summary>Offers the player's gold through the same finalize call as the barter screen.</summary>
    public sealed class MarriageBarterSubmitCoopCommand : ICoopCommand
    {
        public string Prefix => CommandNamespace;
        public string Name => "barter_submit";
        public string Description => "Submits the open proposal with an amount of the player's gold.";
        public CoopCommandSide Side => CoopCommandSide.Client;
        public IExpectedArgs[] ExpectedArgs { get; } = { new ExpectedArgs("gold", "Gold to offer, or 0 for none.") };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (MarriageBarterPatch.RequestPending)
                return CoopCommandResult.Fail("Offer already sent, waiting for the server.");

            var data = MarriageBarterPatch.AuthorizedBarter;
            if (data == null ||
                data.OffererHero != Hero.MainHero || !data.OffererHero.IsControlledByThisInstance() ||
                data.OtherHero != Hero.OneToOneConversationHero ||
                !data.GetOfferedBarterables().OfType<MarriageBarterable>().Any())
                return CoopCommandResult.Fail("No open marriage offer for this client and conversation.");

            var goldTerm = data.GetBarterables().OfType<GoldBarterable>().FirstOrDefault(t => t.OriginalOwner == Hero.MainHero);
            int maxGold = Math.Min(Hero.MainHero.Gold, goldTerm?.MaxAmount ?? 0);
            if (!int.TryParse(args[0], out int gold) || gold < 0 || gold > maxGold)
                return CoopCommandResult.Fail($"Choose an amount of player gold from 0 to {maxGold}.");

            if (goldTerm != null)
            {
                goldTerm.SetIsOffered(gold > 0);
                if (gold > 0) goldTerm.CurrentAmount = gold;
            }

            BarterManager.Instance.ApplyAndFinalizePlayerBarter(Hero.MainHero, data.OtherHero, data);
            return MarriageBarterPatch.RequestPending
                ? CoopCommandResult.Ok("Offer sent.")
                : CoopCommandResult.Fail("Offer was not sent.");
        }
    }

    /// <summary>Reads one negotiating hero's replicated state on any peer, including after the UI closes.</summary>
    public sealed class MarriageBarterStateCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        public MarriageBarterStateCoopCommand(ICommandObjectResolver resolver) => this.resolver = resolver;

        public string Prefix => CommandNamespace;
        public string Name => "barter_state";
        public string Description => "Shows spouse, clan, gold, party, army and local offer state.";
        public CoopCommandSide Side => CoopCommandSide.Both;
        public IExpectedArgs[] ExpectedArgs { get; } = { new ExpectedArgs("hero", "Hero name or id.") };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (!resolver.TryResolveHero(args[0], out var hero, out var error))
                return CoopCommandResult.Fail(error);
            var party = hero.PartyBelongedTo;
            string Id(object value) => value == null ? "none" : resolver.DisplayId(value);
            return CoopCommandResult.Ok($"hero={Id(hero)} spouse={Id(hero.Spouse)} clan={Id(hero.Clan)} gold={hero.Gold} " +
                $"clanLeader={Id(hero.Clan?.Leader)} kingdom={Id(hero.Clan?.Kingdom)} party={Id(party)} partyLeader={Id(party?.LeaderHero)} " +
                $"army={Id(party?.Army)} armyLeaderParty={Id(party?.Army?.LeaderParty)} attached={Id(party?.AttachedTo)} " +
                $"open={MarriageBarterPatch.AuthorizedBarter != null} pending={MarriageBarterPatch.RequestPending}");
        }
    }
}
#endif
