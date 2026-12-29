using Common;
using Coop.Api.Commands;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.SiegeEvents.Interfaces;
using GameInterface.Utils.Commands;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Siege;
using TaleWorlds.Core;
using static TaleWorlds.CampaignSystem.Siege.SiegeEvent;

namespace GameInterface.Services.SiegeEvents.Commands;

/// <summary>Stages siege engines and preparations for server-side siege fixtures.</summary>
internal static class SiegeEngineFixtureCommands
{
    private static CoopCommandResult Succeeded(string output) =>
        new CoopCommandResult(true, output);

    private static CoopCommandResult Failed(string output) =>
        new CoopCommandResult(false, output, "command_failed");

    /// <summary>Clears both sides' engines and prepares a ladder-only assault.</summary>
    public sealed class PrepareLaddersOnlyCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        // Takes the resolver that turns name or id arguments into game objects.
        public PrepareLaddersOnlyCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public string Prefix => "coop.debug.siege";

        public string Name => "prepare_ladders_only";

        public string Description => "Prepares ladders only for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("settlementId", "Settlement name or id; quote names with spaces."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {

            if (ModInformation.IsClient)
            {
                return Failed("This command can only be used by the server");
            }

            if (!resolver.TryResolveSettlement(args[0], out var settlement, out var settlementError))
            {
                return Failed(settlementError);
            }

            var siegeEvent = settlement.SiegeEvent;
            var attackerEngines = siegeEvent?.BesiegerCamp?.SiegeEngines;
            var defenderEngines = settlement.SiegeEngines;
            if (siegeEvent == null || attackerEngines == null || defenderEngines == null)
            {
                return Failed($"{settlement.Name} is not under siege");
            }

            bool attackerCleared = TryClearSiegeEngines(attackerEngines);
            bool defenderCleared = TryClearSiegeEngines(defenderEngines);
            if (!attackerCleared || !defenderCleared)
            {
                return Failed($"Failed to remove the campaign siege engines from {settlement.Name}");
            }

            CompleteSiegePreparations(siegeEvent);

            return Succeeded($"Prepared a ladder-only assault at {settlement.Name} ({settlement.StringId}): " +
                $"preparation={attackerEngines.SiegePreparations.Progress:0.00} attackerEngines=0 defenderEngines=0");

        }
    }

#if DEBUG
    /// <summary>Stages the unfinished-equipment case for the AI siege assault roll.</summary>
    public sealed class StageAiReadinessCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;
        private readonly ISiegeEventInterface siegeEventInterface;

        // Uses the settlement resolver to find the siege and the siege interface to deploy the fixture engines.
        public StageAiReadinessCoopCommand(ICommandObjectResolver resolver, ISiegeEventInterface siegeEventInterface)
        {
            this.resolver = resolver;
            this.siegeEventInterface = siegeEventInterface;
        }

        public string Prefix => "coop.debug.siege";

        public string Name => "stage_ai_readiness";

        public string Description => "Stages a prepared AI siege with an unfinished engine.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("settlementId", "Settlement name or id; quote names with spaces."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (!resolver.TryResolveSettlement(args[0], out var settlement, out var settlementError))
                return Failed(settlementError);

            var siegeEvent = settlement.SiegeEvent;
            var camp = siegeEvent?.BesiegerCamp;
            if (camp == null)
                return Failed($"{settlement.Name} is not under siege");

            var leader = camp.LeaderParty;
            if (leader == null || leader.IsPlayerParty())
                return Failed("The assault readiness fixture needs an AI siege leader.");

            if (leader.MapEvent != null || settlement.Party.MapEvent != null)
                return Failed($"{settlement.Name} already has an active map event.");

            bool attackerCleared = TryClearSiegeEngines(camp.SiegeEngines);
            if (!attackerCleared)
                return Failed($"Failed to clear the attacker siege engines at {settlement.Name}.");

            CompleteSiegePreparations(siegeEvent);

            // 2 built engines and a half-built one give vanilla's penalty 0.5 + 0.25 * 3 = 1.25, which the cap holds at 1
            // The onager and trebuchet share the ranged slots, so the trebuchet takes slot 1.
            var machines = new (SiegeEngineType Type, int Index, float Progress)[]
            {
                (DefaultSiegeEngineTypes.Ram, 0, 1f),
                (DefaultSiegeEngineTypes.Onager, 0, 1f),
                (DefaultSiegeEngineTypes.Trebuchet, 1, 0.5f),
            };
            var staged = new List<string>();
            foreach (var machine in machines)
            {
                var engine = DeployAndFindEngine(siegeEventInterface, siegeEvent, BattleSideEnum.Attacker, machine.Type, machine.Index);
                if (engine == null)
                    return Failed($"Failed to stage {machine.Type.StringId} at {settlement.Name}.");

                engine.SetProgress(machine.Progress);
                if (engine.IsConstructed)
                    siegeEvent.CreateSiegeObject(engine, camp);

                staged.Add($"{engine.SiegeEngine.StringId}={engine.Progress:P0}");
            }

            // Age the siege past the 4-day grace so settlement advantage does not mask the equipment penalty.
            const int siegeAgeDays = 21;
            siegeEvent.SiegeStartTime = CampaignTime.DaysFromNow(-siegeAgeDays);
            return Succeeded($"Staged a {siegeAgeDays}-day AI siege at {settlement.Name}: {string.Join(", ", staged)}");
        }
    }
#endif

    /// <summary>Stages constructed siege engines for the attackers and defenders.</summary>
    public sealed class StageMachinesCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;

        // Takes the resolver that turns name or id arguments into game objects.
        public StageMachinesCoopCommand(ICommandObjectResolver resolver)
        {
            this.resolver = resolver;
        }

        public string Prefix => "coop.debug.siege";

        public string Name => "stage_machines";

        public string Description => "Stages machines for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Server;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("settlementId", "Settlement name or id; quote names with spaces."),
#if DEBUG
            new ExpectedArgs("profile", "Optional defender_interactables or boulders profile.", isRequired: false),
#endif
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {

            if (ModInformation.IsClient)
            {
                return Failed("This command can only be used by the server");
            }

#if DEBUG
            var extraMachines = new List<(BattleSideEnum Side, SiegeEngineType Type, int Index)>();
            if (args.Count > 1)
            {
                switch (args[1])
                {
                    case "boulders":
                        extraMachines.Add((BattleSideEnum.Attacker, DefaultSiegeEngineTypes.Trebuchet, 1));
                        extraMachines.Add((BattleSideEnum.Attacker, DefaultSiegeEngineTypes.FireOnager, 2));
                        break;
                    case "defender_interactables":
                        extraMachines.Add((BattleSideEnum.Defender, DefaultSiegeEngineTypes.Catapult, 1));
                        break;
                    default:
                        return Failed("Unknown siege machine staging profile.");
                }
            }
#endif
            if (!ContainerProvider.TryResolve<ISiegeEventInterface>(out var siegeEventInterface))
            {
                return Failed("Unable to resolve siege fixture services");
            }

            if (!resolver.TryResolveSettlement(args[0], out var settlement, out var settlementError))
            {
                return Failed(settlementError);
            }

            var siegeEvent = settlement.SiegeEvent;
            if (siegeEvent?.BesiegerCamp == null)
            {
                return Failed($"{settlement.Name} is not under siege");
            }

            CompleteSiegePreparations(siegeEvent);

            var machines = new List<(BattleSideEnum Side, SiegeEngineType Type, int Index)>
            {
                (Side: BattleSideEnum.Attacker, Type: DefaultSiegeEngineTypes.Ram, Index: 0),
                (Side: BattleSideEnum.Attacker, Type: DefaultSiegeEngineTypes.Onager, Index: 0),
                (Side: BattleSideEnum.Defender, Type: DefaultSiegeEngineTypes.Ballista, Index: 0),
            };
#if DEBUG
            machines.AddRange(extraMachines);
#endif
            var staged = new List<string>();
            foreach (var machine in machines)
            {
                var progress = DeployAndFindEngine(siegeEventInterface, siegeEvent, machine.Side, machine.Type, machine.Index);
                if (progress == null)
                {
                    return Failed($"Failed to stage {machine.Type.StringId} for {machine.Side}");
                }

                bool needsSiegeObject = !progress.IsConstructed
                    || (machine.Type.IsRanged && progress.RangedSiegeEngine == null);
                if (!progress.IsConstructed)
                {
                    progress.SetProgress(1f);
                }
                if (progress.IsBeingRedeployed)
                {
                    progress.SetRedeploymentProgress(1f);
                }
                if (needsSiegeObject)
                {
                    siegeEvent.CreateSiegeObject(progress, siegeEvent.GetSiegeEventSide(machine.Side));
                }
                if (!progress.IsActive)
                {
                    return Failed($"Failed to activate {machine.Type.StringId} for {machine.Side}");
                }

                staged.Add($"{machine.Side}:{machine.Type.StringId}[{machine.Index}]");
            }

            return Succeeded($"Staged {staged.Count} constructed siege engines at {settlement.Name}: {string.Join(", ", staged)}");

        }
    }

    private static bool TryClearSiegeEngines(SiegeEnginesContainer siegeEngines)
    {
        for (int i = siegeEngines.DeployedRangedSiegeEngines.Length - 1; i >= 0; i--)
        {
            if (siegeEngines.DeployedRangedSiegeEngines[i] != null)
            {
                siegeEngines.RemoveDeployedSiegeEngine(i, isRanged: true, moveToReserve: false);
            }
        }

        for (int i = siegeEngines.DeployedMeleeSiegeEngines.Length - 1; i >= 0; i--)
        {
            if (siegeEngines.DeployedMeleeSiegeEngines[i] != null)
            {
                siegeEngines.RemoveDeployedSiegeEngine(i, isRanged: false, moveToReserve: false);
            }
        }

        while (siegeEngines.ReservedSiegeEngines.Count > 0)
        {
            var siegeEngine = siegeEngines.ReservedSiegeEngines[0];
            if (!siegeEngines.RemovedSiegeEngineFromReservedSiegeEngines(siegeEngine))
            {
                break;
            }
        }

        return siegeEngines.DeployedSiegeEngines.Count == 0 && siegeEngines.ReservedSiegeEngines.Count == 0;
    }

    // Returns null when the requested slot is missing, empty, or holds a different engine after deployment.
    private static SiegeEngineConstructionProgress DeployAndFindEngine(ISiegeEventInterface siegeEventInterface, SiegeEvent siegeEvent,
        BattleSideEnum side, SiegeEngineType type, int index)
    {
        siegeEventInterface.DeploySiegeEngine(siegeEvent, side, type, index);
        var engines = siegeEvent.GetSiegeEventSide(side).SiegeEngines;
        var slots = type.IsRanged ? engines.DeployedRangedSiegeEngines : engines.DeployedMeleeSiegeEngines;
        var engine = index < slots.Length ? slots[index] : null;
        return engine?.SiegeEngine == type ? engine : null;
    }

    private static void CompleteSiegePreparations(SiegeEvent siegeEvent)
    {
        var attacker = siegeEvent.GetSiegeEventSide(BattleSideEnum.Attacker);
        var preparations = attacker.SiegeEngines.SiegePreparations;
        if (preparations.IsConstructed) return;

        preparations.SetProgress(1f);
        siegeEvent.CreateSiegeObject(preparations, attacker);
    }
}
