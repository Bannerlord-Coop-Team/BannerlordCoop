#if DEBUG
using Common;
using Coop.Api.Commands;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.NavalScenarios;
using GameInterface.Services.ObjectManager;
using Missions.Battles;
using NavalDLC.Missions.Objects;
using Newtonsoft.Json;
using System;
using System.Linq;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.MountAndBlade;

namespace Missions.Naval;

// coop.debug.naval.scenario_status
/// <summary>DEBUG: reports the naval scenario on this machine: preset, phase, steps and, in its battle, the hull counts and result.</summary>
public sealed class NavalScenarioStatusCoopCommand : ICoopCommand
{
    private readonly INavalScenarioState state;
    private readonly IObjectManager objectManager;
    private readonly INavalForeignHullRegistry foreignHulls;

    // Takes the scenario state, the object ids and the registry that tells this client's copies apart.
    public NavalScenarioStatusCoopCommand(INavalScenarioState state, IObjectManager objectManager, INavalForeignHullRegistry foreignHulls)
    {
        this.state = state;
        this.objectManager = objectManager;
        this.foreignHulls = foreignHulls;
    }

    public string Prefix => "coop.debug.naval";

    public string Name => "scenario_status";

    public string Description =>
        "Reports the naval scenario's preset, phase, pending steps, hulls per owner, AI hulls and result.";

    public CoopCommandSide Side => CoopCommandSide.Both;

    public IExpectedArgs[] ExpectedArgs { get; } = Array.Empty<IExpectedArgs>();

    // Reports this machine's scenario as one NAVAL_SCENARIO_STATUS JSON line.
    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        var config = state.Current;
        if (config == null) return new CoopCommandResult(true, "NAVAL_SCENARIO_STATUS none");

        var status = new
        {
            preset = config.Preset,
            scenario = config.ScenarioId,
            mapEvent = config.MapEventId,
            phase = (ModInformation.IsServer ? ServerPhaseOf(config) : state.Phase).ToString(),
            players = config.ControllerIds,
            knobs = new
            {
                ships = config.ShipsPerPlayer,
                enemyHulls = config.EnemyHulls,
                hull = config.HullId,
                placement = config.Placement.ToString(),
                spacing = config.Spacing,
                delay = config.DelaySeconds,
                reconnect = config.ReconnectSeconds,
                who = config.DisconnectBattleHost ? config.DisconnectNonHost ? "nonhost" : "host" : null,
                drop = config.DisconnectBattleHost ? config.GracefulDisconnect ? "leave" : "hard" : null,
                entry = EntryName(config.Entry),
                town = config.Entry == NavalScenarioEntry.Blockade ? config.BlockadeSettlementId : null,
                weapons = config.ArmedShipsPerParty,
                ram = config.RammedShipsPerParty,
                reserve = config.ReserveTroops,
            },
            pending = state.Steps.Where(step => step.Status == NavalScenarioStepStatus.Pending).Select(step => step.Name).ToArray(),
            steps = state.Steps.Select(step => new { name = step.Name, status = step.Status.ToString(), detail = step.Detail }).ToArray(),
            battle = ModInformation.IsServer ? null : InspectBattle(config),
        };

        return new CoopCommandResult(true, "NAVAL_SCENARIO_STATUS " + JsonConvert.SerializeObject(status));
    }

    // The status line's name for how the scenario's map event starts.
    private static string EntryName(NavalScenarioEntry entry) => entry switch
    {
        NavalScenarioEntry.Duel => "duel",
        NavalScenarioEntry.Encounter => "campaign_engage",
        NavalScenarioEntry.Blockade => "blockade_attack",
        _ => "start_battle_action",
    };

    // The server runs no mission, so the phase it reports follows the map event (claimed for a mission, then finalized),
    // read without moving the state's own phase.
    private NavalScenarioPhase ServerPhaseOf(NavalScenarioConfig config)
    {
        // An ended scenario stays ended, and the encounter preset's map event may still be to come from the campaign AI.
        if (state.Phase == NavalScenarioPhase.Ended || string.IsNullOrEmpty(config.MapEventId)) return state.Phase;

        if (!objectManager.TryGetObject(config.MapEventId, out MapEvent mapEvent) || mapEvent.IsFinalized)
            return NavalScenarioPhase.Ended;
        if (ServerBattleModeArbiter.IsMissionClaimed(config.MapEventId) && state.Phase < NavalScenarioPhase.Fighting)
            return NavalScenarioPhase.Fighting;
        return state.Phase;
    }

    // The counters coop.debug.naval.inspect reports, for this client's copy of the scenario's battle.
    private object InspectBattle(NavalScenarioConfig config)
    {
        var mission = Mission.Current;
        var controller = mission?.GetMissionBehavior<CoopBattleController>();
        if (controller == null || controller.Session.InstanceId != config.MapEventId) return null;

        var ships = controller.MissionComponent.ShipRegistry.Ships.ToArray();
        var npcHulls = ships.Where(ship => ship.IsNpcParty).ToArray();
        return new
        {
            isHost = controller.Session.IsLocalHost,
            deploymentCommitted = controller.Deployment.IsCommitted,
            hullsPerOwner = ships.Where(ship => !ship.IsNpcParty)
                .GroupBy(ship => ship.CurrentAuthority ?? "none")
                .ToDictionary(group => group.Key, group => group.Count()),
            aiHulls = new
            {
                total = npcHulls.Length,
                sinkingOrSunk = npcHulls.Count(ship => (ship.Hull as MissionShip)?.IsSinking == true),
                ownedHere = npcHulls.Count(ship => ship.CurrentAuthority == controller.Session.OwnControllerId),
            },
            // Whether each hull mounts a ship siege weapon here, for the M12 weapon gates.
            hulls = ships.Select(ship => new
            {
                ship = NavalContactProbe.Short(ship.ShipId),
                owner = ship.CurrentAuthority,
                ai = ship.IsNpcParty,
                hasWeapon = (ship.Hull as MissionShip)?.ShipSiegeWeapon != null,
                hasRam = (ship.Hull as MissionShip)?._ram != null,
            }).ToArray(),
            // How the copies exist here and how close every hull pair came, for the ramming preset above all.
            copyModes = ships.Where(ship => ship.Hull is MissionShip hull && foreignHulls.Contains(hull))
                .Select(ship => NavalContactProbe.Short(ship.ShipId) + "=" + NavalSteeredCopies.ModeName((MissionShip)ship.Hull)).ToArray(),
            closestApproach = NavalContactProbe.InspectApproaches(),
            result = mission.MissionEnded ? CoopNavalBattleEndLogic.DescribeResult(mission.MissionResult) : "running",
        };
    }
}
#endif
