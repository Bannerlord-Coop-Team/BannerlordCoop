using Coop.Api.Commands;
using GameInterface.Services.Armies.Extensions;
using GameInterface.Services.PartyBases.Extensions;
using GameInterface.Utils.Commands;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.Core;

namespace GameInterface.Services.SiegeEvents.Commands;

/// <summary>Finishes an AI siege through the server's assault and capture path without waiting for simulation.</summary>
public sealed class SiegeCaptureCoopCommand : ICoopCommand
{
    private readonly ICommandObjectResolver resolver;

    public SiegeCaptureCoopCommand(ICommandObjectResolver resolver)
    {
        this.resolver = resolver;
    }

    public string Prefix => "coop.debug.siege";
    public string Name => "capture";
    public string Description => "Starts an AI-only assault and immediately awards the settlement to the besiegers.";
    public CoopCommandSide Side => CoopCommandSide.Server;
    public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
    {
        new ExpectedArgs("settlementId", "Settlement name or id; quote names with spaces."),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (!resolver.TryResolveSettlement(args[0], out var settlement, out var error))
            return Failed(error);

        var siege = settlement.SiegeEvent;
        var attacker = siege?.BesiegerCamp?.LeaderParty;
        if (attacker == null)
            return Failed($"{settlement.Name} has no active siege leader");
        if (attacker.MapEvent != null || settlement.Party.MapEvent != null)
            return Failed($"Cannot capture {settlement.Name} during an active battle");
        bool playerInvolved = siege.GetInvolvedPartiesForEventType(MapEvent.BattleTypes.Siege)
            .Any(party => party.IsPlayerParty() || party.MobileParty?.Army?.IsPlayerArmy() == true);
        if (playerInvolved)
            return Failed($"A player is involved in the siege of {settlement.Name}");

        var previousFaction = settlement.MapFaction;
        if (!FactionManager.IsAtWarAgainstFaction(attacker.MapFaction, previousFaction))
            return Failed($"The siege leader's faction must be at war with {settlement.Name}'s faction");

        StartBattleAction.ApplyStartAssaultAgainstWalls(attacker, settlement);
        var assault = settlement.Party.MapEvent;
        if (assault?.IsSiegeAssault != true)
            return Failed($"Failed to start an AI siege assault against {settlement.Name}");

        assault.SetOverrideWinner(BattleSideEnum.Attacker);
        assault.FinalizeEvent();

        bool captured = settlement.MapFaction != previousFaction;
        if (!captured)
            return Failed($"The assault did not capture {settlement.Name}");

        return new CoopCommandResult(true, $"{attacker.StringId} captured {settlement.Name} ({settlement.StringId})");
    }

    private static CoopCommandResult Failed(string output) => new CoopCommandResult(false, output, "command_failed");
}
