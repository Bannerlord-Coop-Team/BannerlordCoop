using Common;
using Common.Commands;
using GameInterface.Utils.Commands;
using TaleWorlds.CampaignSystem;
using Issue = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsToOffloadStolenGoodsIssueBehavior.GangLeaderNeedsToOffloadStolenGoodsIssue;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsToOffloadStolenGoods.Commands;

internal sealed class GangLeaderGoodsAcceptCoopCommand : ICoopCommand
{
    private readonly ICommandObjectResolver resolver;

    public GangLeaderGoodsAcceptCoopCommand(ICommandObjectResolver resolver)
    {
        this.resolver = resolver;
    }

    public string Prefix => "coop.debug.issues.gang_leader_goods";

    public string Name => "accept";

    public string Description => "Accepts a hero's stolen goods issue as a quest for the local player, like its offer dialog does.";

    public CoopCommandSide Side => CoopCommandSide.Client;

    public IExpectedArgs[] ExpectedArgs { get; } = {
        new ExpectedArgs("hero_id", "Name or id of the hero offering the issue; quote names with spaces."),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (ModInformation.IsServer)
        {
            return Failed("Run coop.debug.issues.gang_leader_goods.accept on a client.");
        }

        if (!resolver.TryResolveHero(args[0], out var giver, out var error))
        {
            return Failed(error);
        }

        if (!(giver.Issue is Issue issue) || !issue.IsOngoingWithoutQuest)
        {
            return Failed($"{giver.Name} does not offer the stolen goods issue");
        }

        issue.StartIssueWithQuest();

        return new CoopCommandResult(true, $"Asked the server to accept the stolen goods issue from {giver.Name}");
    }

    private static CoopCommandResult Failed(string output) =>
        new CoopCommandResult(false, output, "command_failed");
}
