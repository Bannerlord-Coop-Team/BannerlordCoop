#if DEBUG
using Coop.Api.Commands;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.Party.Commands;
using GameInterface.Services.Players;
using GameInterface.Utils.Commands;
using System.Linq;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MapEvents.Commands;

/// <summary>Starts a field battle between two chosen parties, so connected players land on the encounter menu.</summary>
public sealed class StartEncounterCoopCommand : ICoopCommand
{
    private readonly ICommandObjectResolver resolver;
    private readonly IPlayerManager playerManager;

    public StartEncounterCoopCommand(ICommandObjectResolver resolver, IPlayerManager playerManager)
    {
        this.resolver = resolver;
        this.playerManager = playerManager;
    }

    public string Prefix => "coop.debug.map_event";

    public string Name => "start_encounter";

    public string Description => "Starts a field battle between two hostile parties and their attached army members, skipping the conversation.";

    public CoopCommandSide Side => CoopCommandSide.Server;

    public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
    {
        new ExpectedArgs("attacker_party_id", "Attacking mobile party name or id; pass the leader of an army."),
        new ExpectedArgs("defender_party_id", "Defending mobile party name or id; pass the leader of an army."),
    };

    // Brings the AI side to the other party, then starts the battle the way an AI attack on the map does.
    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (!resolver.TryResolveMobileParty(args[0], out var attacker, out var error) ||
            !resolver.TryResolveMobileParty(args[1], out var defender, out error))
            return Failed(error);
        if (attacker == defender)
            return Failed("Attacker and defender must be different parties.");

        string refusal = FindRefusal(attacker) ?? FindRefusal(defender);
        if (refusal != null)
            return Failed(refusal);
        if (attacker.IsPlayerParty() && defender.IsPlayerParty())
            return Failed("For two players use coop.debug.map_event.start_player_field_battle.");
        if (attacker.MapFaction?.IsAtWarWith(defender.MapFaction) != true)
            return Failed($"{attacker.MapFaction?.StringId} and {defender.MapFaction?.StringId} are not at war.");

        var moved = attacker.IsPlayerParty() ? defender : attacker;
        var target = moved == attacker ? defender.Position : attacker.Position;
        foreach (var party in moved.AttachedParties.Append(moved).ToArray())
            PartyCommands.MovePartyToPosition(party, target.X, target.Y, target.IsOnLand);

        StartBattleAction.Apply(attacker.Party, defender.Party);

        var mapEvent = attacker.MapEvent;
        if (mapEvent == null || mapEvent != defender.MapEvent)
            return Failed("The game did not create a map event for these parties.");

        return new CoopCommandResult(true, $"START_ENCOUNTER mapEvent={resolver.DisplayId(mapEvent)} " +
            $"attackers={DescribeSide(mapEvent.AttackerSide)} defenders={DescribeSide(mapEvent.DefenderSide)}");
    }

    // Returns why a party can't start a field battle now, or null when it can.
    private string FindRefusal(MobileParty party)
    {
        string id = resolver.DisplayId(party);
        if (!party.IsActive || party.MemberRoster.TotalHealthyCount == 0)
            return $"Party {id} is inactive or has no healthy troops.";
        if (party.MapEvent != null)
            return $"Party {id} is already in map event {resolver.DisplayId(party.MapEvent)}.";
        if (party.CurrentSettlement != null || party.BesiegerCamp != null)
            return $"Party {id} must be outside settlements and sieges.";
        if (party.IsCurrentlyAtSea)
            return $"Party {id} is at sea; use coop.debug.map_event.start_naval.";
        if (party.AttachedTo != null)
            return $"Party {id} is attached to {resolver.DisplayId(party.AttachedTo)}; pass that army leader.";
        if (playerManager.TryGetPlayer(party, out var player) && !playerManager.IsConnected(player))
            return $"The player of party {id} is not connected.";
        return null;
    }

    private string DescribeSide(MapEventSide side) =>
        string.Join(",", side.Parties.Select(party => resolver.DisplayId(party.Party.MobileParty)));

    private static CoopCommandResult Failed(string output) => new CoopCommandResult(false, output, "command_failed");
}
#endif
