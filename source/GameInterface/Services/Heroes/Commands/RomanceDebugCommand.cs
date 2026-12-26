using Common;
using Coop.Api.Commands;
using GameInterface;
using GameInterface.Services.Barters.Patches;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.Heroes.RomanceFlow;
using GameInterface.Services.ObjectManager;
using GameInterface.Utils.Commands;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.BarterSystem;
using TaleWorlds.CampaignSystem.BarterSystem.Barterables;
using TaleWorlds.CampaignSystem.Party;
using Romance = TaleWorlds.CampaignSystem.Romance;

namespace GameInterface.Services.Heroes.Commands;

internal class RomanceDebugCommand
{
    private const string CommandNamespace = "coop.debug.romance";

    private static CoopCommandResult Succeeded(string output) =>
        new CoopCommandResult(true, output);

    private static CoopCommandResult Failed(string output) =>
        new CoopCommandResult(false, output, "command_failed");

#if DEBUG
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

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args) => RunOnGameThread(Prefix + "." + Name, () =>
        {
            if (ModInformation.IsServer || Campaign.Current?.ConversationManager?.IsConversationInProgress != true ||
                Hero.MainHero?.IsControlledByThisInstance() != true || Hero.OneToOneConversationHero == null)
                return Failed("Start a conversation with the other clan's leader on the owner client.");
            if (MarriageBarterPatch.AuthorizedBarter != null) return Failed("A marriage barter is already open.");
            if (!resolver.TryResolveHero(args[0], out var proposed, out var error) ||
                !resolver.TryResolveHero(args[1], out var proposer, out error)) return Failed(error);

            var other = Hero.OneToOneConversationHero;
            if (other.Clan?.Leader != other || proposed.Clan == proposer.Clan ||
                !((proposed.Clan == other.Clan && proposer.Clan == Hero.MainHero.Clan) ||
                  (proposer.Clan == other.Clan && proposed.Clan == Hero.MainHero.Clan)))
                return Failed("Choose one hero from each negotiating clan.");

            var pair = Tuple.Create(proposed, proposer);
            int discount = proposed == Hero.MainHero || proposer == Hero.MainHero
                ? (int)(Romance.GetRomanticState(proposed, proposer)?.ScoreFromPersuasion ?? 0f) : 0;
            BarterManager.Instance.StartBarterOffer(Hero.MainHero, other, PartyBase.MainParty, other.PartyBelongedTo?.Party,
                null, (term, data, _) => BarterManager.Instance.InitializeMarriageBarterContext(term, data, pair),
                discount, false, new[] { new MarriageBarterable(Hero.MainHero, PartyBase.MainParty, proposed, proposer) });
            return MarriageBarterPatch.AuthorizedBarter == null
                ? Failed("Marriage barter authorization was not requested.") : Succeeded("Authorization requested.");
        });
    }

    /// <summary>Offers the player's gold through the same finalize call as the barter screen.</summary>
    public sealed class MarriageBarterSubmitCoopCommand : ICoopCommand
    {
        public string Prefix => CommandNamespace;
        public string Name => "barter_submit";
        public string Description => "Submits the open proposal with an amount of the player's gold.";
        public CoopCommandSide Side => CoopCommandSide.Client;
        public IExpectedArgs[] ExpectedArgs { get; } = { new ExpectedArgs("gold", "Gold to offer, or 0 for none.") };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args) => RunOnGameThread(Prefix + "." + Name, () =>
        {
            var data = MarriageBarterPatch.AuthorizedBarter;
            if (ModInformation.IsServer || data == null || MarriageBarterPatch.RequestPending ||
                data.OffererHero != Hero.MainHero || !data.OffererHero.IsControlledByThisInstance() ||
                data.OtherHero != Hero.OneToOneConversationHero ||
                !data.GetOfferedBarterables().OfType<MarriageBarterable>().Any())
                return Failed("No open marriage offer for this client and conversation.");

            var term = data.GetBarterables().OfType<GoldBarterable>().FirstOrDefault(t => t.OriginalOwner == Hero.MainHero);
            if (!int.TryParse(args[0], out int gold) || gold < 0 || gold > Hero.MainHero.Gold || gold > (term?.MaxAmount ?? 0))
                return Failed("Choose an available amount of player gold.");
            if (term != null)
            {
                term.SetIsOffered(gold > 0);
                if (gold > 0) term.CurrentAmount = gold;
            }

            BarterManager.Instance.ApplyAndFinalizePlayerBarter(Hero.MainHero, data.OtherHero, data);
            return MarriageBarterPatch.RequestPending ? Succeeded("Offer sent.") : Failed("Offer was not sent.");
        });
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

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args) => RunOnGameThread(Prefix + "." + Name, () =>
        {
            if (!resolver.TryResolveHero(args[0], out var hero, out var error)) return Failed(error);
            var party = hero.PartyBelongedTo;
            string Id(object value) => value == null ? "none" : resolver.DisplayId(value);
            return Succeeded($"hero={Id(hero)} spouse={Id(hero.Spouse)} clan={Id(hero.Clan)} gold={hero.Gold} " +
                $"clanLeader={Id(hero.Clan?.Leader)} kingdom={Id(hero.Clan?.Kingdom)} party={Id(party)} partyLeader={Id(party?.LeaderHero)} " +
                $"army={Id(party?.Army)} leader={Id(party?.Army?.LeaderParty)} attached={Id(party?.AttachedTo)} " +
                $"open={MarriageBarterPatch.AuthorizedBarter != null} pending={MarriageBarterPatch.RequestPending}");
        });
    }
#endif

    public sealed class RomanceListCoopCommand : ICoopCommand
    {
        public string Prefix => CommandNamespace;

        public string Name => "list";

        public string Description => "Lists current romance states.";

        public CoopCommandSide Side => CoopCommandSide.Both;

        public IExpectedArgs[] ExpectedArgs { get; } = Array.Empty<IExpectedArgs>();

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            const string command = CommandNamespace + ".list";
            return RunOnGameThread(command, () =>
            {
                if (!CommandHelpers.TryGetObjectManager(out var objectManager, out string error))
                    return Failed(error);

                var states = Romance.RomanticStateList;
                if (states == null || states.Count == 0)
                    return Succeeded("No romance states exist.");

                var result = new StringBuilder();
                foreach (var state in states)
                {
                    if (state != null) result.AppendLine(FormatState(state, objectManager));
                }

                return Succeeded(result.Length == 0 ? "No romance states exist." : result.ToString());
            });
        }
    }

    public sealed class RomanceHelpCoopCommand : ICoopCommand
    {
        public string Prefix => CommandNamespace;

        public string Name => "help";

        public string Description => "Describes the romance debug commands.";

        public CoopCommandSide Side => CoopCommandSide.Both;

        public IExpectedArgs[] ExpectedArgs { get; } = Array.Empty<IExpectedArgs>();

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            return Succeeded($"{CommandNamespace}.list; {CommandNamespace}.status <player_hero_id> <npc_hero_id>; " +
                $"{CommandNamespace}.start|compatible|agree|marry|divorce <player_hero_id> <npc_hero_id>; " +
                $"{CommandNamespace}.fail_practicalities <first_hero_id> <second_hero_id>. " +
                "Only start, compatible, fail_practicalities, agree, marry, and divorce require the server console. " +
                "Divorce does not restore pre-marriage clan or party changes.");
        }
    }

    public sealed class RomanceStatusCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        public RomanceStatusCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public string Prefix => CommandNamespace;

        public string Name => "status";

        public string Description => "Reports romance state for a player and NPC.";

        public CoopCommandSide Side => CoopCommandSide.Both;

        public IExpectedArgs[] ExpectedArgs { get; } = CreatePairArguments();

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            const string command = CommandNamespace + ".status";
            return RunOnGameThread(command, () =>
            {
                if (!TryGetPlayerNpcPair(resolver, args, out var playerHero, out var targetHero, out string error))
                    return Failed(error);
                if (!CommandHelpers.TryGetObjectManager(out var objectManager, out error))
                    return Failed(error);

                var state = Romance.GetRomanticState(playerHero, targetHero);
                return Succeeded(state == null
                    ? $"No romance state exists between {FormatHero(playerHero, objectManager)} and {FormatHero(targetHero, objectManager)}."
                    : $"{FormatState(state, objectManager)}; " +
                      $"spouses={playerHero.Spouse?.StringId ?? "none"}/{targetHero.Spouse?.StringId ?? "none"}");
            });
        }
    }

    public sealed class RomanceStartCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        public RomanceStartCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public string Prefix => CommandNamespace;

        public string Name => "start";

        public string Description => "Starts courtship between a player and NPC.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = CreatePairArguments();

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            const string command = CommandNamespace + ".start";
            if (ModInformation.IsClient) return Failed("Command can only be run on the server.");

            return RunOnGameThread(command, () =>
            {
                if (!TryGetPlayerNpcPair(resolver, args, out var playerHero, out var targetHero, out string error))
                    return Failed(error);
                if (!TryGetRomanceAuthority(out var romanceAuthority, out error))
                    return Failed(error);
                if (!romanceAuthority.TryValidateStateChange(
                        playerHero,
                        targetHero,
                        Romance.RomanceLevelEnum.CourtshipStarted,
                        out error))
                    return Failed(error);

                ChangeRomanticStateAction.Apply(
                    playerHero,
                    targetHero,
                    Romance.RomanceLevelEnum.CourtshipStarted);
                return Succeeded($"Changed romance between {playerHero.Name} and {targetHero.Name} to {Romance.RomanceLevelEnum.CourtshipStarted}.");
            });
        }
    }

    public sealed class RomanceCompatibleCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        public RomanceCompatibleCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public string Prefix => CommandNamespace;

        public string Name => "compatible";

        public string Description => "Marks a romance pair as compatible.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = CreatePairArguments();

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            const string command = CommandNamespace + ".compatible";
            if (ModInformation.IsClient) return Failed("Command can only be run on the server.");

            return RunOnGameThread(command, () =>
            {
                if (!TryGetPlayerNpcPair(resolver, args, out var playerHero, out var targetHero, out string error))
                    return Failed(error);
                if (!TryGetRomanceAuthority(out var romanceAuthority, out error))
                    return Failed(error);
                if (!romanceAuthority.TryValidateStateChange(
                        playerHero,
                        targetHero,
                        Romance.RomanceLevelEnum.CoupleDecidedThatTheyAreCompatible,
                        out error))
                    return Failed(error);

                ChangeRomanticStateAction.Apply(
                    playerHero,
                    targetHero,
                    Romance.RomanceLevelEnum.CoupleDecidedThatTheyAreCompatible);
                return Succeeded($"Changed romance between {playerHero.Name} and {targetHero.Name} to {Romance.RomanceLevelEnum.CoupleDecidedThatTheyAreCompatible}.");
            });
        }
    }

    public sealed class RomanceFailPracticalitiesCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        public RomanceFailPracticalitiesCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public string Prefix => CommandNamespace;

        public string Name => "fail_practicalities";

        public string Description => "Sets a marriage fixture pair to failed in practicalities.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("first_hero_id", "First hero name or id; quote names with spaces.", true),
            new ExpectedArgs("second_hero_id", "Second hero name or id; quote names with spaces.", true),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            const string command = CommandNamespace + ".fail_practicalities";
            if (ModInformation.IsClient) return Failed("Command can only be run on the server.");

            return RunOnGameThread(command, () =>
            {
                if (!resolver.TryResolveHero(args[0], out var firstHero, out string error))
                    return Failed(error);
                if (!resolver.TryResolveHero(args[1], out var secondHero, out error))
                    return Failed(error);
                if (firstHero == secondHero || !firstHero.IsAlive || !secondHero.IsAlive ||
                    firstHero.Spouse != null || secondHero.Spouse != null)
                    return Failed("Both fixture heroes must exist, be alive, distinct, and unmarried.");

                ChangeRomanticStateAction.Apply(
                    firstHero,
                    secondHero,
                    Romance.RomanceLevelEnum.FailedInPracticalities);
                if (Romance.GetRomanticLevel(firstHero, secondHero) != Romance.RomanceLevelEnum.FailedInPracticalities)
                    return Failed("The romance state did not change to FailedInPracticalities.");
                return Succeeded($"Changed romance between {firstHero.Name} and {secondHero.Name} to {Romance.RomanceLevelEnum.FailedInPracticalities}.");
            });
        }
    }

    public sealed class RomanceAgreeCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        public RomanceAgreeCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public string Prefix => CommandNamespace;

        public string Name => "agree";

        public string Description => "Marks a romance pair as agreed on marriage.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = CreatePairArguments();

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            const string command = CommandNamespace + ".agree";
            if (ModInformation.IsClient) return Failed("Command can only be run on the server.");

            return RunOnGameThread(command, () =>
            {
                if (!TryGetPlayerNpcPair(resolver, args, out var playerHero, out var targetHero, out string error))
                    return Failed(error);
                if (!TryGetRomanceAuthority(out var romanceAuthority, out error))
                    return Failed(error);
                if (!romanceAuthority.TryValidateStateChange(
                        playerHero,
                        targetHero,
                        Romance.RomanceLevelEnum.CoupleAgreedOnMarriage,
                        out error))
                    return Failed(error);

                ChangeRomanticStateAction.Apply(
                    playerHero,
                    targetHero,
                    Romance.RomanceLevelEnum.CoupleAgreedOnMarriage);
                return Succeeded($"Changed romance between {playerHero.Name} and {targetHero.Name} to {Romance.RomanceLevelEnum.CoupleAgreedOnMarriage}.");
            });
        }
    }

    public sealed class RomanceMarryCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        public RomanceMarryCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public string Prefix => CommandNamespace;

        public string Name => "marry";

        public string Description => "Marries a player hero and NPC hero.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = CreatePairArguments();

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            const string command = CommandNamespace + ".marry";
            if (ModInformation.IsClient) return Failed("Command can only be run on the server.");

            return RunOnGameThread(command, () =>
            {
                if (!TryGetPlayerNpcPair(resolver, args, out var playerHero, out var targetHero, out string error))
                    return Failed(error);
                if (!TryGetRomanceAuthority(out var romanceAuthority, out error))
                    return Failed(error);
                if (!romanceAuthority.TryValidateMarriage(playerHero, targetHero, out error))
                    return Failed(error);

                MarriageAction.Apply(playerHero, targetHero);
                return playerHero.Spouse == targetHero && targetHero.Spouse == playerHero
                    ? Succeeded($"Married {playerHero.Name} to {targetHero.Name}.")
                    : Failed($"Marriage between {playerHero.Name} and {targetHero.Name} did not complete.");
            });
        }
    }

    public sealed class RomanceDivorceCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        public RomanceDivorceCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public string Prefix => CommandNamespace;

        public string Name => "divorce";

        public string Description => "Divorces a player hero and NPC hero.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = CreatePairArguments();

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            const string command = CommandNamespace + ".divorce";
            if (ModInformation.IsClient) return Failed("Command can only be run on the server.");

            return RunOnGameThread(command, () =>
            {
                if (!TryGetPlayerNpcPair(resolver, args, out var playerHero, out var targetHero, out string error))
                    return Failed(error);
                if (playerHero.Spouse != targetHero || targetHero.Spouse != playerHero)
                    return Failed($"{playerHero.Name} and {targetHero.Name} are not married to each other.");

                playerHero.Spouse = null;
                ChangeRomanticStateAction.Apply(playerHero, targetHero, Romance.RomanceLevelEnum.Ended);

                return playerHero.Spouse == null &&
                       targetHero.Spouse == null &&
                       Romance.GetRomanticLevel(playerHero, targetHero) == Romance.RomanceLevelEnum.Ended
                    ? Succeeded($"Divorced {playerHero.Name} and {targetHero.Name}.")
                    : Failed($"Divorce between {playerHero.Name} and {targetHero.Name} did not complete.");
            });
        }
    }

    private static IExpectedArgs[] CreatePairArguments() => new IExpectedArgs[]
    {
        new ExpectedArgs("player_hero_id", "Player hero name or id; quote names with spaces."),
        new ExpectedArgs("npc_hero_id", "NPC hero name or id; quote names with spaces."),
    };

    // Resolves the player and NPC heroes by name or id and checks which side is player-controlled.
    private static bool TryGetPlayerNpcPair(
        ICommandObjectResolver resolver,
        IReadOnlyList<string> args,
        out Hero playerHero,
        out Hero targetHero,
        out string error)
    {
        playerHero = null;
        targetHero = null;
        error = null;

        if (!resolver.TryResolveHero(args[0], out playerHero, out error)) return false;
        if (!resolver.TryResolveHero(args[1], out targetHero, out error)) return false;

        if (!playerHero.IsPlayerHero())
        {
            error = $"Hero '{playerHero.Name}' is not player-controlled.";
            return false;
        }

        if (targetHero.IsPlayerHero())
        {
            error = "Player-to-player romance is not supported.";
            return false;
        }

        return true;
    }

    private static CoopCommandResult RunOnGameThread(string command, Func<CoopCommandResult> action)
    {
        CoopCommandResult result = Failed($"{command} did not complete.");
        GameThread.RunSafe(() => result = action(), blocking: true, context: command);
        return result;
    }

    private static bool TryGetRomanceAuthority(out IRomanceAuthority romanceAuthority, out string error)
    {
        if (ContainerProvider.TryResolve(out romanceAuthority))
        {
            error = null;
            return true;
        }

        error = "Could not resolve RomanceAuthority from container.";
        return false;
    }

    private static string FormatState(Romance.RomanticState state, IObjectManager objectManager) =>
        $"{FormatHero(state.Person1, objectManager)} <-> {FormatHero(state.Person2, objectManager)}: " +
        $"{state.Level}, progress={state.ProgressToNextLevel}, lastVisit={state.LastVisit}, persuasion={state.ScoreFromPersuasion}";

    private static string FormatHero(Hero hero, IObjectManager objectManager)
    {
        if (hero == null) return "<missing hero>";

        return objectManager.TryGetId(hero, out var heroId)
            ? $"{heroId} ({hero.Name})"
            : $"<unregistered> ({hero.Name})";
    }
}
