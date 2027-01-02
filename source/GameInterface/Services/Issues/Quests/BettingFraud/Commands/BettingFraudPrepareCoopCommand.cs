using Coop.Api.Commands;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Utils.Commands;
using System.Globalization;
using System.Linq;
using TaleWorlds.CampaignSystem;
using Issue = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudIssue;

namespace GameInterface.Services.Issues.Quests.BettingFraud.Commands;

/// <summary>Lets a player take Betting Fraud in a town: lowers its security, sets the player's clan renown and names a gang leader.</summary>
internal sealed class BettingFraudPrepareCoopCommand : ICoopCommand
{
    private readonly ICommandObjectResolver resolver;
    private readonly IObjectManager objectManager;
    private readonly IPlayerManager playerManager;

    public BettingFraudPrepareCoopCommand(ICommandObjectResolver resolver, IObjectManager objectManager, IPlayerManager playerManager)
    {
        this.resolver = resolver;
        this.objectManager = objectManager;
        this.playerManager = playerManager;
    }

    public string Prefix => "coop.debug.issues.betting_fraud";

    public string Name => "prepare";

    public string Description => "Sets a town's security to 40 and a player's clan renown, then names the town's gang leader to give BettingFraudIssue to.";

    public CoopCommandSide Side => CoopCommandSide.Server;

    public IExpectedArgs[] ExpectedArgs { get; } = {
        new ExpectedArgs("controller_id", "The controller id of the player who will take the quest, see coop.debug.players.list."),
        new ExpectedArgs("settlement_id", "Name or id of a town, for example town_ES1 or Danustica; quote names with spaces."),
        new ExpectedArgs("renown", "The clan renown to set, 50 by default.", false),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (!playerManager.TryGetPlayer(args[0], out var player) ||
            !objectManager.TryGetObject<Clan>(player.ClanId, out var playerClan))
        {
            return Failed($"Player with controller id '{args[0]}' or their clan was not found");
        }

        if (!resolver.TryResolveSettlement(args[1], out var settlement, out var error) || settlement.Town == null)
        {
            return Failed(error ?? $"{args[1]} is not a town");
        }

        var renown = 50f;
        if (args.Count > 2 && !float.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out renown))
        {
            return Failed($"{args[2]} is not a number");
        }

        settlement.Town.Security = 40f;
        playerClan.AddRenown(renown - playerClan.Renown);

        var giver = settlement.Notables.FirstOrDefault(notable =>
            notable.IsAlive && notable.IsGangLeader && (notable.Issue == null || notable.Issue is Issue));
        if (giver == null || !objectManager.TryGetId(giver, out var giverId))
        {
            return Failed($"{settlement.Name} has no registered gang leader without another issue");
        }

        return new CoopCommandResult(true,
            $"BETTING_FRAUD_GIVER={giverId} name={giver.Name} security={settlement.Town.Security} renown={playerClan.Renown}");
    }

    private static CoopCommandResult Failed(string output) =>
        new CoopCommandResult(false, output, "command_failed");
}
