#if DEBUG
using Coop.Api.Commands;
using GameInterface.Services.MapEvents.TroopSupply;
using Newtonsoft.Json;
using System;
using System.Linq;
using System.Text;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.GauntletUI.Mission.Singleplayer;
using TaleWorlds.MountAndBlade.ViewModelCollection.OrderOfBattle;

namespace GameInterface.Services.MapEvents.Commands;

/// <summary>Reports who commands each battle formation, for the reinforcement Delegate Command checks in #3462.</summary>
internal class FormationControlCommands
{
    private static CoopCommandResult Succeeded(string output) =>
        new CoopCommandResult(true, output);

    private static CoopCommandResult Failed(string output) =>
        new CoopCommandResult(false, output, "command_failed");

    /// <summary>Checks the deployed agent and assigns it through the local order of battle before Ready.</summary>
    public sealed class CaptainStateCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.battle";
        public string Name => "captain_state";
        public string Description => "Finds a deployed hero and optionally assigns it as captain.";
        public CoopCommandSide Side => CoopCommandSide.Client;
        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("character_id", "Hero character id from the party roster."),
            new ExpectedArgs("formation_index", "Assign to this formation index from captain_state.", false)
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            var mission = Mission.Current;
            var order = mission?.GetMissionBehavior<MissionGauntletOrderOfBattleUIHandler>()?._dataSource;
            if (order?.IsEnabled != true || mission.PlayerTeam == null)
                return Failed("Open the order of battle before Ready.");

            var agents = mission.Teams.Where(team => team.Side == mission.PlayerTeam.Side)
                .SelectMany(team => team.ActiveAgents)
                .Where(candidate => candidate.Character?.IsHero == true && candidate.Character.StringId == args[0]).ToArray();
            // Null for a missing or ambiguous id, which leaves the hero unselectable.
            var agent = agents.Length == 1 ? agents[0] : null;
            var formations = order._allFormations.Where(item => item.HasFormation).ToArray();
            var hero = order._allHeroes.FirstOrDefault(item => item.Agent == agent);
            bool selectable = hero != null && hero.IsShown && !hero.IsDisabled;
            if (args.Count == 2)
            {
                if (!selectable || !int.TryParse(args[1], out int index))
                    return Failed("Expected one selectable deployed hero and a formation index.");
                var error = AssignCaptain(order, formations, hero, index);
                if (error != null) return Failed(error);
            }

            return Succeeded("LIVE_TEST_JSON=" + JsonConvert.SerializeObject(new
            {
                characterId = args[0], live = agents.Length,
                partyId = (agent?.Origin as CoopAgentOrigin)?.MapEventPartyId,
                playerGeneral = order.IsPlayerGeneral, selectable,
                formations = formations.Select(item => new
                {
                    index = item.Formation.Index, captain = item.Formation.Captain?.Character?.StringId
                })
            }));
        }

        internal static string AssignCaptain(OrderOfBattleVM order, OrderOfBattleFormationItemVM[] formations,
            OrderOfBattleHeroItemVM hero, int formationIndex)
        {
            var target = formations.FirstOrDefault(item => item.Formation.Index == formationIndex);
            if (target == null) return "No such formation in the order of battle.";

            // Selection can toggle a preselected hero off, and a captain requires exactly one selected hero.
            order.ExecuteClearHeroSelection();
            hero.ExecuteSelection();
            if (!target.IsAcceptingCaptain)
            {
                order.ExecuteClearHeroSelection();
                return "This formation cannot accept the selected captain.";
            }

            target.ExecuteAcceptCaptain();
            if (target.Formation.Captain != hero.Agent)
                return "The deployment did not assign the requested captain.";

            return null;
        }
    }

    // coop.debug.battle.formation_control_state [hold|charge]
    /// <summary>Lists every non-empty formation with its AI control, player owner and movement order. With an order,
    /// the local player first issues it to all selectable formations through its order controller, like the order menu.</summary>
    public sealed class FormationControlStateCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.battle";

        public string Name => "formation_control_state";

        public string Description => "Reports formation AI control and orders, optionally after a player hold or charge order.";

        public CoopCommandSide Side => CoopCommandSide.Client;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("order", "hold or charge, issued by the local player to all of its formations first.", false),
        };

        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            var mission = Mission.Current;
            if (mission == null)
                return Failed("No active mission.");

            string issued = "none";
            if (args.Count == 1)
            {
                if (!TryParseOrder(args[0], out var orderType))
                    return Failed("The optional order must be 'hold' or 'charge'.");

                var orderController = mission.PlayerTeam?.PlayerOrderController;
                if (orderController == null)
                    return Failed("The player team has no order controller.");

                orderController.SelectAllFormations();
                orderController.SetOrder(orderType);
                orderController.ClearSelectedFormations();
                issued = orderType.ToString();
            }

            var playerTeam = mission.PlayerTeam;
            var output = new StringBuilder();
            output.Append($"FORMATION_CONTROL_STATE issued={issued} mainAgentActive={Agent.Main != null && Agent.Main.IsActive()} " +
                $"playerGeneral={playerTeam?.IsPlayerGeneral ?? false} playerSergeant={playerTeam?.IsPlayerSergeant ?? false}");

            foreach (var team in mission.Teams)
            {
                string role = TeamRole(mission, team);
                foreach (var formation in team.FormationsIncludingEmpty)
                {
                    if (formation.CountOfUnits == 0) continue;

                    output.Append($"\nteam={role} side={team.Side} formation={formation.FormationIndex} " +
                        $"units={formation.CountOfUnits} ai={formation.IsAIControlled} " +
                        $"playerOwner={formation.PlayerOwner != null} " +
                        $"order={formation.GetReadonlyMovementOrderReference().OrderType}");
                }
            }

            return Succeeded(output.ToString());
        }

        private static bool TryParseOrder(string value, out OrderType orderType)
        {
            if (string.Equals(value, "hold", StringComparison.OrdinalIgnoreCase))
            {
                orderType = OrderType.StandYourGround;
                return true;
            }

            if (string.Equals(value, "charge", StringComparison.OrdinalIgnoreCase))
            {
                orderType = OrderType.Charge;
                return true;
            }

            orderType = OrderType.None;
            return false;
        }

        private static string TeamRole(Mission mission, Team team)
        {
            if (team == mission.PlayerTeam) return "player";
            if (team == mission.PlayerAllyTeam) return "ally";
            if (mission.PlayerTeam != null && team.IsEnemyOf(mission.PlayerTeam)) return "enemy";
            return "other";
        }
    }
}
#endif
