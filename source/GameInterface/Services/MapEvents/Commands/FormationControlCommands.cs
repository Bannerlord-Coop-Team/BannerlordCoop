#if DEBUG
using Coop.Api.Commands;
using GameInterface.Services.MapEvents.TroopSupply;
using Newtonsoft.Json;
using System;
using System.Globalization;
using System.Linq;
using System.Text;
using TaleWorlds.Core;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.GauntletUI.Mission.Singleplayer;
using TaleWorlds.MountAndBlade.View.MissionViews.Order;
using TaleWorlds.MountAndBlade.ViewModelCollection.OrderOfBattle;

namespace GameInterface.Services.MapEvents.Commands;

/// <summary>Reports who commands each battle formation, and gives player orders through the game's own order UI.</summary>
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

    // coop.debug.battle.order_menu <all|slot[,slot...]> [order_id]
    /// <summary>Opens the battle order menu on the given slots, then optionally gives one of its orders.
    /// The bar layout has no click bindings, so these are the menu's own handlers for the formation and order keys.</summary>
    public sealed class OrderMenuCoopCommand : ICoopCommand
    {
        private const int SelectAllIndex = 100;

        public string Prefix => "coop.debug.battle";

        public string Name => "order_menu";

        public string Description => "Selects formations in the battle order menu and optionally gives a menu order, such as order_toggle_transfer.";

        public CoopCommandSide Side => CoopCommandSide.Client;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("slots", "all, or comma separated formation indexes from 0 to 7."),
            new ExpectedArgs("order_id", "A menu order id, such as order_movement_charge. Omit it to leave the menu open.", false),
        };

        // Selects the slots, and gives the order only when vanilla selected exactly those slots.
        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            var orderUi = Mission.Current?.GetMissionBehavior<MissionGauntletSingleplayerOrderUIHandler>();
            var menu = orderUi?._dataSource;
            if (menu == null)
                return Failed("No battle order menu is available.");
            if (orderUi.IsDeployment)
                return Failed("The order menu opens after deployment; use ui_action on the Order of Battle screen.");

            bool all = string.Equals(args[0], "all", StringComparison.OrdinalIgnoreCase);
            int[] slots = all ? Array.Empty<int>() : ParseSlots(args[0]);
            if (!all && slots.Length == 0)
                return Failed("Slots must be 'all' or comma separated formation indexes from 0 to 7.");

            orderUi.SelectFormationAtIndex(all ? SelectAllIndex : slots[0]);
            if (!menu.IsToggleOrderShown)
                return Failed("Vanilla did not open the order menu: the main agent is dead or not controlled, or commands no troops.");
            foreach (int slot in slots.Skip(1))
            {
                var item = menu.TroopController.TroopList.FirstOrDefault(troop => troop.Formation.Index == slot);
                if (item != null) menu.TroopController.AddSelectedFormation(item);
            }

            int[] selected = menu.OrderController.SelectedFormations.Select(formation => formation.Index).OrderBy(index => index).ToArray();
            string selection = $"selected={string.Join(",", selected)}";
            // Vanilla selects every formation when the pressed slot can't be selected.
            if (!all && !selected.SequenceEqual(slots))
                return Failed($"Not every requested slot can be selected, so no order was given. The menu is open. {selection}");
            if (args.Count == 1)
                return Succeeded($"ORDER_MENU {selection} order=none menuOpen=True");

            var orders = menu.OrderSets.SelectMany(set => set.Orders).ToArray();
            var order = orders.FirstOrDefault(candidate => candidate.Order.StringId == args[1]);
            if (order == null)
                return Failed($"The open menu has no order '{args[1]}'. {selection} " +
                    $"orders={string.Join(",", orders.Select(candidate => candidate.Order.StringId).Distinct())}");

            order.ExecuteAction(orderUi.GetVisualOrderExecutionParameters());
            menu.TryCloseToggleOrder();
            return Succeeded($"ORDER_MENU {selection} order={args[1]} menuOpen={menu.IsToggleOrderShown} " +
                $"transferOpen={menu.TroopController.IsTransferActive}");
        }

        // Returns the distinct slots in order, or nothing when any of them is not a slot.
        private static int[] ParseSlots(string value)
        {
            int[] slots = value.Split(',')
                .Select(part => int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int slot) ? slot : -1)
                .Distinct().OrderBy(slot => slot).ToArray();
            return slots.All(slot => slot >= 0 && slot < 8) ? slots : Array.Empty<int>();
        }
    }

    // coop.debug.battle.place_formation <right> <forward> <width> <turn_degrees>
    /// <summary>Places the formation selected on the Order of Battle screen, as drawing its line on the ground does.</summary>
    public sealed class PlaceFormationCoopCommand : ICoopCommand
    {
        public string Prefix => "coop.debug.battle";

        public string Name => "place_formation";

        public string Description => "Moves, turns and resizes the selected formation during deployment.";

        public CoopCommandSide Side => CoopCommandSide.Client;

        public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
        {
            new ExpectedArgs("right", "Metres to move right of the current facing; negative moves left."),
            new ExpectedArgs("forward", "Metres to move forward; negative moves back."),
            new ExpectedArgs("width", "Width of the drawn line in metres."),
            new ExpectedArgs("turn_degrees", "Counterclockwise turn in degrees."),
        };

        // Runs the last step of the ground drag, with the line worked out from the arguments instead of the cursor.
        public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
        {
            if (!TryParse(args[0], out float right) || !TryParse(args[1], out float forward) ||
                !TryParse(args[2], out float width) || !TryParse(args[3], out float turn) || width <= 0f)
                return Failed("All arguments must be numbers up to 1000, and the width must be positive.");

            var mission = Mission.Current;
            var placer = mission?.GetMissionBehavior<OrderTroopPlacer>();
            if (placer == null || mission.Mode != MissionMode.Deployment)
                return Failed("Formations can only be placed during deployment.");
            var selected = mission.PlayerTeam?.PlayerOrderController?.SelectedFormations;
            if (selected == null || selected.Count != 1 || placer.SuspendTroopPlacer)
                return Failed($"Select exactly one formation first, by clicking its card or marker with ui_action. selected={selected?.Count ?? 0}");

            var formation = selected[0];
            var start = formation.CreateNewOrderWorldPosition(WorldPosition.WorldPositionEnforcedCache.GroundVec3);
            var end = start;
            var facing = formation.Direction;
            var center = start.AsVec2 + (facing.RightVec() * right) + (facing * forward);
            facing.RotateCCW(turn * ((float)Math.PI / 180f));
            var halfLine = facing.RightVec() * (width / 2f);
            start.SetVec2(center - halfLine);
            end.SetVec2(center + halfLine);
            if (!placer.OrderFlag.IsPositionOnValidGround(start))
                return Failed("The line starts on blocked ground or outside the deployment area; the formation was not moved.");

            placer.UpdateFormationDrawingForMovementOrder(true, start, end, true);
            placer.OnUnitDeployed?.Invoke();
            return Succeeded(FormattableString.Invariant(
                $"PLACE_FORMATION slot={formation.Index} position={formation.OrderPosition.x:F1},{formation.OrderPosition.y:F1} ") +
                FormattableString.Invariant($"direction={formation.Direction.x:F3},{formation.Direction.y:F3} width={formation.Width:F1}"));
        }

        private static bool TryParse(string value, out float number) =>
            float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && Math.Abs(number) <= 1000f;
    }
}
#endif
