using Coop.Api.Commands;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Utils.Commands;
using TaleWorlds.CampaignSystem.Actions;
using Quest = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssueQuest;

namespace GameInterface.Services.Issues.Quests.SnareTheWealthy.Commands;

/// <summary>Uses the village action because setting VillageState alone does not dispatch the raid.</summary>
internal class SnareTheWealthyLootCoopCommand : ICoopCommand
{
    private readonly ICommandObjectResolver resolver;
    private readonly IIssueOwnerResolver owners;

    public SnareTheWealthyLootCoopCommand(ICommandObjectResolver resolver, IIssueOwnerResolver owners)
    {
        this.resolver = resolver;
        this.owners = owners;
    }

    public string Prefix => "coop.debug.issues.snare";
    public string Name => "loot";
    public string Description => "Loots the active quest's target village.";
    public CoopCommandSide Side => CoopCommandSide.Server;
    public IExpectedArgs[] ExpectedArgs { get; } = { new ExpectedArgs("giver", "Gang leader id.") };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (!resolver.TryResolveHero(args[0], out var giver, out var error))
            return new CoopCommandResult(false, error, "command_failed");
        if (!(giver.Issue?.IssueQuest is Quest quest) || !owners.TryResolveOwnerParty(giver.Issue, out var party))
            return new CoopCommandResult(false, "No active escort for this giver", "command_failed");

        ChangeVillageStateAction.ApplyBySettingToLooted(quest._targetSettlement, party);
        return new CoopCommandResult(true, $"Looted {quest._targetSettlement.StringId}");
    }
}
