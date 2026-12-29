using Coop.Api.Commands;
using GameInterface.Utils.Commands;
using System.Linq;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using Quest = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssueQuest;

namespace GameInterface.Services.Issues.Quests.SnareTheWealthy.Commands;

/// <summary>Starts a battle without the gang. Other parties normally ignore this caravan until the deadline.</summary>
internal class SnareTheWealthyAttackCaravanCoopCommand : ICoopCommand
{
    private readonly ICommandObjectResolver resolver;

    public SnareTheWealthyAttackCaravanCoopCommand(ICommandObjectResolver resolver) => this.resolver = resolver;

    public string Prefix => "coop.debug.issues.snare";
    public string Name => "attack_caravan";
    public string Description => "Starts a bandit attack on the escorted caravan.";
    public CoopCommandSide Side => CoopCommandSide.Server;
    public IExpectedArgs[] ExpectedArgs { get; } = { new ExpectedArgs("giver", "Gang leader id.") };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (!resolver.TryResolveHero(args[0], out var giver, out var error))
            return new CoopCommandResult(false, error, "command_failed");
        if (!(giver.Issue?.IssueQuest is Quest quest) || quest._caravanParty?.IsActive != true ||
            quest._caravanParty.MapEvent != null || quest._gangParty?.CurrentSettlement == null)
            return new CoopCommandResult(false, "Start the escort before meeting the gang", "command_failed");

        var caravan = quest._caravanParty;
        var bandit = MobileParty.All.Where(party => party.IsActive && party.IsBandit && !party.IsCurrentlyUsedByAQuest &&
            !party.IsCurrentlyAtSea && party.CurrentSettlement == null && party.MapEvent == null && party.MemberRoster.TotalHealthyCount > 0)
            .OrderBy(party => party.Position.DistanceSquared(caravan.Position)).FirstOrDefault();
        if (bandit == null) return new CoopCommandResult(false, "No free bandit party", "command_failed");

        StartBattleAction.Apply(bandit.Party, caravan.Party);
        return caravan.MapEvent == null
            ? new CoopCommandResult(false, "The caravan battle did not start", "command_failed")
            : new CoopCommandResult(true, $"Caravan attacked in {caravan.MapEvent.StringId}");
    }
}
