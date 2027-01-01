using Common;
using Coop.Api.Commands;
using GameInterface;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.Heroes.RomanceFlow;
using GameInterface.Services.ObjectManager;
using GameInterface.Utils.Commands;
using System;
using System.Collections.Generic;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using Romance = TaleWorlds.CampaignSystem.Romance;

namespace GameInterface.Services.Heroes.Commands;

internal class RomanceDebugCommand
{
    private const string CommandNamespace = "coop.debug.romance";

    private static CoopCommandResult Succeeded(string output) =>
        new CoopCommandResult(true, output);

    private static CoopCommandResult Failed(string output) =>
        new CoopCommandResult(false, output, "command_failed");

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
                $"{CommandNamespace}.fail_practicalities|repair_marriage <first_hero_id> <second_hero_id>. " +
                "Only start, compatible, fail_practicalities, agree, marry, repair_marriage and divorce require the server console. " +
#if DEBUG
                $"On the client, run {CommandNamespace}.barter_open <proposed_to> <proposer> then {CommandNamespace}.barter_submit <gold>. " +
                $"On either side, run {CommandNamespace}.barter_state <hero>. " +
#endif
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

    /// <summary>Finishes a saved marriage without replaying the wedding, relation gain or payment.</summary>
    public sealed class RomanceRepairMarriageCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;
        private readonly IMarriageCompletion completion;

        public RomanceRepairMarriageCoopCommand(ICommandObjectResolver resolver, IMarriageCompletion completion)
        {
            this.resolver = resolver;
            this.completion = completion;
        }

        public string Prefix => CommandNamespace;
        public string Name => "repair_marriage";
        public string Description => "Finishes a mutual marriage with mismatched clans or romance.";
        public CoopCommandSide Side => CoopCommandSide.Server;
        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("first_hero_id", "First hero name or id; quote names with spaces.", true),
            new ExpectedArgs("second_hero_id", "Second hero name or id; quote names with spaces.", true),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (ModInformation.IsClient) return Failed("Command can only be run on the server.");

            return RunOnGameThread(CommandNamespace + ".repair_marriage", () =>
            {
                if (!resolver.TryResolveHero(args[0], out var first, out var error) ||
                    !resolver.TryResolveHero(args[1], out var second, out error)) return Failed(error);

                var before = DescribePair(first, second);
                if (!completion.TryRepair(first, second, out error)) return Failed($"{error} {before}");
                return Succeeded($"Before: {before}\nAfter: {DescribePair(first, second)}");
            });
        }

        private static string DescribePair(Hero first, Hero second) =>
            $"{DescribeHero(first)}, {DescribeHero(second)}, romance={Romance.GetRomanticLevel(first, second)}";

        private static string DescribeHero(Hero hero) =>
            $"{hero.StringId} (spouse={hero.Spouse?.StringId ?? "none"}, clan={hero.Clan?.StringId ?? "none"}, " +
            $"party={hero.PartyBelongedTo?.StringId ?? "none"}, governor={hero.GovernorOf?.StringId ?? "none"})";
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
