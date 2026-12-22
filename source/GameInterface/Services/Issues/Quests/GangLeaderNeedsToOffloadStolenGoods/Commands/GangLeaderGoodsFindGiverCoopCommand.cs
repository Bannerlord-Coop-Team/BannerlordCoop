using Coop.Api.Commands;
using GameInterface.Services.ObjectManager;
using GameInterface.Utils.Commands;
using System.Linq;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsToOffloadStolenGoods.Commands;

internal sealed class GangLeaderGoodsFindGiverCoopCommand : ICoopCommand
{
    private readonly ICommandObjectResolver resolver;
    private readonly IObjectManager objectManager;

    public GangLeaderGoodsFindGiverCoopCommand(ICommandObjectResolver resolver, IObjectManager objectManager)
    {
        this.resolver = resolver;
        this.objectManager = objectManager;
    }

    public string Prefix => "coop.debug.issues.gang_leader_goods";

    public string Name => "find_giver";

    public string Description => "Names a notable of a town with no issue, a gang leader if there is one, to give the stolen goods issue to.";

    public CoopCommandSide Side => CoopCommandSide.Server;

    public IExpectedArgs[] ExpectedArgs { get; } = {
        new ExpectedArgs("settlement_id", "Name or id of a town, for example town_ES1 or Danustica; quote names with spaces."),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (!resolver.TryResolveSettlement(args[0], out var settlement, out var error))
        {
            return Failed(error);
        }

        var giver = settlement.Notables
            .Where(notable => notable.Issue == null && notable.IsAlive)
            .OrderByDescending(notable => notable.IsGangLeader)
            .FirstOrDefault();

        if (giver == null || !objectManager.TryGetId(giver, out var giverId))
        {
            return Failed($"{settlement.Name} has no registered notable without an issue");
        }

        return new CoopCommandResult(true, $"GANG_LEADER_GOODS_GIVER={giverId} name={giver.Name} gangLeader={giver.IsGangLeader}");
    }

    private static CoopCommandResult Failed(string output) =>
        new CoopCommandResult(false, output, "command_failed");
}
