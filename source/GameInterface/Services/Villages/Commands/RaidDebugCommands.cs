using Common;
using Coop.Api.Commands;
using Common.Network;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Messages;
#if DEBUG
using Coop.Api.Messaging;
using GameInterface.Services.Armies.Commands;
using GameInterface.Services.Heroes.Enum;
using GameInterface.Services.Heroes.Interaces;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.MobileParties.Messages.Behavior;
using GameInterface.Services.ObjectManager;
using GameInterface.Utils.Commands;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
#endif

namespace GameInterface.Services.Villages.Commands;

public class RaidDebugCommands
{
    private static CoopCommandResult Succeeded(string output) =>
        new CoopCommandResult(true, output);

    private static CoopCommandResult Failed(string output) =>
        new CoopCommandResult(false, output, "command_failed");

    public sealed class AllowRaidAiInterventionCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.mapevent";

        public string Name => "allow_raid_ai_intervention";

        public string Description => "Controls raid ai intervention for co-op debugging.";

        public CoopCommandSide Side => CoopCommandSide.Both;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("mode", "The mode."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            var value = args[0].ToLowerInvariant();
            switch (value)
            {
                case "on":
                case "true":
                case "1":
                    return Succeeded(ApplyRaidAiInterventionConfig(true));
                case "off":
                case "false":
                case "0":
                    return Succeeded(ApplyRaidAiInterventionConfig(false));
                case "toggle":
                    return Succeeded(ApplyRaidAiInterventionConfig(!MapEventConfig.AllowRaidAiIntervention));
                case "status":
                    return Succeeded(RaidAiInterventionConfigHandler.StatusText.ToString());
                default:
                    return Failed("Invalid action. Use on, off, toggle, or status.");
            }
        }
    }

    private static string ApplyRaidAiInterventionConfig(bool allow)
    {
        MapEventConfig.AllowRaidAiIntervention = allow;

        if (ModInformation.IsServer)
        {
            if (ContainerProvider.TryResolve<RaidAiInterventionConfigHandler>(out var handler))
                handler.SetAndBroadcast(allow);

            return RaidAiInterventionConfigHandler.StatusText.ToString();
        }

        if (ContainerProvider.TryResolve<INetwork>(out var network))
            network.SendAll(new NetworkRequestRaidAiInterventionConfigChange(allow));

        return RaidAiInterventionConfigHandler.StatusText.ToString() + " (server update requested)";
    }

#if DEBUG
    /// <summary>Records a player raid before Send troops and brings a defending lord into its continuation.</summary>
    public sealed class ReinforceRaidCoopCommand : ICoopCommand
    {
        private readonly ICommandObjectResolver resolver;
        private readonly IObjectManager objects;
        private readonly ITimeControlInterface time;
        private readonly IMessageBroker broker;
        private (MapEvent Battle, string Id, Village Village, MobileParty Raider, IFaction Attacker, Kingdom Defender) first;

        public ReinforceRaidCoopCommand(ICommandObjectResolver resolver, IObjectManager objects,
            ITimeControlInterface time, IMessageBroker broker)
        {
            this.resolver = resolver;
            this.objects = objects;
            this.time = time;
            this.broker = broker;
        }

        public string Prefix => "coop.debug.mapevent";
        public string Name => "reinforce_raid";
        public string Description => "Record the first raid battle, then reinforce the resumed raid on a disposable save.";
        public CoopCommandSide Side => CoopCommandSide.Server;
        public IExpectedArgs[] ExpectedArgs { get; } =
        {
            new ExpectedArgs("village", "Village name or id, such as village_A1_1."),
            new ExpectedArgs("action", "record before Send troops, join after the result screens."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (!resolver.TryResolveVillage(args[0], out var village, out var error))
                return Failed(error);

            var raid = village.Settlement.Party.MapEvent;
            if (!raid.IsLiveRaid() || raid.MapEventSettlement != village.Settlement || raid.HasWinner)
                return Failed($"No raid is running at {village.Settlement.StringId}.");
            if (time.GetTimeControl() != TimeControlEnum.Pause)
                return Failed("Pause the server before recording or reinforcing a raid.");
            if (!MapEventConfig.AllowRaidAiIntervention)
                return Failed("Enable coop.debug.mapevent.allow_raid_ai_intervention on first.");

            var raider = raid.AttackerSide.LeaderParty?.MobileParty;
            if (raider == null || raider.MapEvent != raid || !raider.IsPlayerParty() || !MapEventDebugCommands.IsOnLand(raider) ||
                !objects.TryGetId(raider, out var raiderId) || !objects.TryGetId(raid, out var eventId))
                return Failed("Need a registered land raid led by a player.");
            if (village.MapFaction is not Kingdom kingdom || !FactionManager.IsAtWarAgainstFaction(raider.MapFaction, kingdom))
                return Failed("The raider must be at war with the village's kingdom.");

            if (args[1] == "record")
            {
                if (!raid.HasDefenderTroops())
                    return Failed("Record the defended raid before the first Send troops.");

                first = (raid, eventId, village, raider, raider.MapFaction, kingdom);
                return Succeeded($"firstBattle={eventId} raider={raiderId} attacker={first.Attacker.StringId} defender={kingdom.StringId}");
            }
            if (args[1] != "join")
                return Failed("Use record or join.");
            if (first.Battle == null)
                return Failed("Record the first battle before Send troops.");
            if (first.Village != village || first.Raider != raider || first.Attacker != raider.MapFaction || first.Defender != kingdom)
                return Failed("The village, raider or factions changed since the first battle.");
            if (!first.Battle.IsFinalized || first.Battle.BattleState != BattleState.AttackerVictory ||
                objects.Contains(first.Id) || !raid.IsUnopposedVillageRaid())
                return Failed("Wait for the first attacker victory, finish the result screens and resume unopposed raiding.");

            return JoinDefender(raid, eventId, raider, raiderId, kingdom);
        }

        private CoopCommandResult JoinDefender(MapEvent raid, string eventId, MobileParty raider, string raiderId, Kingdom kingdom)
        {
            var defenders = MobileParty.AllLordParties
                .Where(p => ArmyRemovalFixtureSetupCommand.IsIdleAlliedLord(p, kingdom) && !p.IsPlayerParty() &&
                    MapEventDebugCommands.IsOnLand(p) && p.MemberRoster.TotalHealthyCount > 0 &&
                    raid.CanPartyJoinBattle(p.Party, BattleSideEnum.Defender))
                .OrderBy(p => p.MemberRoster.TotalHealthyCount)
                .ThenBy(p => p.StringId, System.StringComparer.Ordinal);
            foreach (var party in defenders)
            {
                if (!objects.TryGetId(party, out var mobileId) || !objects.TryGetId(party.Party, out var partyId))
                    continue;

                party.Position = raider.Position;
                party.SetMoveModeHold();
                party.ResetNavigationToHold();
                broker.Publish(this, new PartyBehaviorChangeAttempted(party, forcePosition: true, resetMovementToHold: true));
                StartBattleAction.Apply(party.Party, raider.Party);

                // The second fight uses the continuation's event. The new defender entry distinguishes the join.
                var participant = raid.FindMapEventParty(party.Party, out var side);
                if (side != raid.DefenderSide || !objects.TryGetId(participant, out var participantId))
                    return Failed($"Party {mobileId} moved but did not join raid {eventId} as a registered defender.");

                var firstId = first.Id;
                first = default;
                return Succeeded($"firstBattle={firstId} continuation={eventId} raider={raiderId} " +
                    $"reinforcement={mobileId} partyBase={partyId} secondBattle={eventId} mapEventParty={participantId} " +
                    $"healthy={party.MemberRoster.TotalHealthyCount}");
            }
            return Failed($"No free registered AI lord of {kingdom.StringId} can defend raid {eventId}.");
        }
    }

    public sealed class PrepareRaidLootWarningCoopCommand : ICoopCommand
    {
        private readonly IRaidLootWarningFixture fixture;

        public PrepareRaidLootWarningCoopCommand(IRaidLootWarningFixture fixture)
        {
            this.fixture = fixture;
        }

        public string Prefix => "coop.debug.mapevent";
        public string Name => "raid_loot_warning_prepare";
        public string Description => "Stages Polisia on an explicitly disposable baseline for issue 3262.";
        public CoopCommandSide Side => CoopCommandSide.Server;
        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("controllerId", "Registered controller id, or only-connected for a one-client session."),
            new ExpectedArgs("baseline", "Must be disposable-baseline; reload the copied baseline between cases."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args) => fixture.Prepare(args[0], args[1]);
    }

    public sealed class RaidLootWarningStateCoopCommand : ICoopCommand
    {
        private readonly IRaidLootWarningFixture fixture;

        public RaidLootWarningStateCoopCommand(IRaidLootWarningFixture fixture)
        {
            this.fixture = fixture;
        }

        public string Prefix => "coop.debug.mapevent";
        public string Name => "raid_loot_warning_state";
        public string Description => "Reads issue 3262 party, event and native loot UI state without advancing it.";
        public CoopCommandSide Side => CoopCommandSide.Both;
        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("controllerId", "Registered controller id, or only-connected for a one-client session."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args) => fixture.ReadState(args[0]);
    }

    public sealed class StartRaidLootWarningCoopCommand : ICoopCommand
    {
        private readonly IRaidLootWarningFixture fixture;

        public StartRaidLootWarningCoopCommand(IRaidLootWarningFixture fixture)
        {
            this.fixture = fixture;
        }

        public string Prefix => "coop.debug.mapevent";
        public string Name => "raid_loot_warning_start";
        public string Description => "Requests the production settlement entry for issue 3262.";
        public CoopCommandSide Side => CoopCommandSide.Client;
        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("controllerId", "Registered controller id, or only-connected for a one-client session."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args) => fixture.StartRaid(args[0]);
    }

    public sealed class RequestRaidLootWarningCoopCommand : ICoopCommand
    {
        private readonly IRaidLootWarningFixture fixture;

        public RequestRaidLootWarningCoopCommand(IRaidLootWarningFixture fixture)
        {
            this.fixture = fixture;
        }

        public string Prefix => "coop.debug.mapevent";
        public string Name => "raid_loot_warning_request_raid";
        public string Description => "Requests the issue 3262 production village raid after settlement entry is approved.";
        public CoopCommandSide Side => CoopCommandSide.Client;
        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("controllerId", "Registered controller id, or only-connected for a one-client session."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args) => fixture.RequestRaid(args[0]);
    }

    public sealed class CompleteRaidLootWarningSimulationCoopCommand : ICoopCommand
    {
        private readonly IRaidLootWarningFixture fixture;

        public CompleteRaidLootWarningSimulationCoopCommand(IRaidLootWarningFixture fixture)
        {
            this.fixture = fixture;
        }

        public string Prefix => "coop.debug.mapevent";
        public string Name => "raid_loot_warning_complete_simulation";
        public string Description => "Resolves the captured simulation on the server or accepts its completed result on the client.";
        public CoopCommandSide Side => CoopCommandSide.Both;
        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("controllerId", "Registered controller id, or only-connected for a one-client session."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args) => fixture.CompleteSimulation(args[0]);
    }

    public sealed class CompleteRaidLootWarningPartyCoopCommand : ICoopCommand
    {
        private readonly IRaidLootWarningFixture fixture;

        public CompleteRaidLootWarningPartyCoopCommand(IRaidLootWarningFixture fixture)
        {
            this.fixture = fixture;
        }

        public string Prefix => "coop.debug.mapevent";
        public string Name => "raid_loot_warning_complete_party";
        public string Description => "Completes the issue 3262 production loot Party screen action.";
        public CoopCommandSide Side => CoopCommandSide.Client;
        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("controllerId", "Registered controller id, or only-connected for a one-client session."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args) => fixture.CompleteLootParty(args[0]);
    }

    public sealed class ShowRaidLootWarningCoopCommand : ICoopCommand
    {
        private readonly IRaidLootWarningFixture fixture;

        public ShowRaidLootWarningCoopCommand(IRaidLootWarningFixture fixture)
        {
            this.fixture = fixture;
        }

        public string Prefix => "coop.debug.mapevent";
        public string Name => "raid_loot_warning_show";
        public string Description => "Runs the issue 3262 production inventory completion action.";
        public CoopCommandSide Side => CoopCommandSide.Client;
        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("controllerId", "Registered controller id, or only-connected for a one-client session."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args) => fixture.ShowLootWarning(args[0]);
    }

    public sealed class AcceptRaidLootWarningCoopCommand : ICoopCommand
    {
        private readonly IRaidLootWarningFixture fixture;

        public AcceptRaidLootWarningCoopCommand(IRaidLootWarningFixture fixture)
        {
            this.fixture = fixture;
        }

        public string Prefix => "coop.debug.mapevent";
        public string Name => "raid_loot_warning_accept";
        public string Description => "Runs the captured issue 3262 warning affirmative action.";
        public CoopCommandSide Side => CoopCommandSide.Client;
        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("controllerId", "Registered controller id, or only-connected for a one-client session."),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args) => fixture.AcceptLootWarning(args[0]);
    }
#endif
}
