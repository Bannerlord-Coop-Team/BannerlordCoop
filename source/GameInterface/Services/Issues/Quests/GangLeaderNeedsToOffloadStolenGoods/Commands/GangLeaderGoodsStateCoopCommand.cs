using Coop.Api.Commands;
using GameInterface.Utils.Commands;
using TaleWorlds.CampaignSystem;
using Quest = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsToOffloadStolenGoodsIssueBehavior.GangLeaderNeedsToOffloadStolenGoodsIssueQuest;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsToOffloadStolenGoods.Commands;

internal sealed class GangLeaderGoodsStateCoopCommand : ICoopCommand
{
    private readonly ICommandObjectResolver resolver;

    public GangLeaderGoodsStateCoopCommand(ICommandObjectResolver resolver)
    {
        this.resolver = resolver;
    }

    public string Prefix => "coop.debug.issues.gang_leader_goods";

    public string Name => "state";

    public string Description => "Reports this machine's copy of a gang leader's stolen goods quest: hideout, price, payment, fight, goods and whether it runs here.";

    public CoopCommandSide Side => CoopCommandSide.Both;

    public IExpectedArgs[] ExpectedArgs { get; } = {
        new ExpectedArgs("hero_id", "Name or id of the gang leader who gave the quest; quote names with spaces."),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (!resolver.TryResolveHero(args[0], out var giver, out var error))
        {
            return new CoopCommandResult(false, error, "command_failed");
        }

        if (!(giver.Issue?.IssueQuest is Quest quest))
        {
            return new CoopCommandResult(false, $"{giver.Name} has no stolen goods quest", "command_failed");
        }

        return new CoopCommandResult(true,
            $"GANG_LEADER_GOODS ongoing={quest.IsOngoing} hideout={quest._questHideout?.StringId} price={quest._stolenTradeGoodPrice} " +
            $"paying={quest._isPayingForGoods} fighting={quest._isFightingForGoods} hasGoods={quest._playerHasTheGoods} " +
            $"merchant={quest._counterOfferHero?.StringId} running={Campaign.Current.QuestManager.Quests.Contains(quest)}");
    }
}
