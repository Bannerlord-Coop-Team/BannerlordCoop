using Coop.Api.Commands;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using System;
using System.Linq;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using Behavior = SandBox.Issues.SnareTheWealthyIssueBehavior;
using Issue = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssue;

namespace GameInterface.Services.Issues.Quests.SnareTheWealthy.Commands;

/// <summary>Prints the exact give command, preferring a town with a natural offer.</summary>
internal class SnareTheWealthyFindGiverCoopCommand : ICoopCommand
{
    private readonly IQuestTypeRegistry registry;
    private readonly IObjectManager objects;

    public SnareTheWealthyFindGiverCoopCommand(IQuestTypeRegistry registry, IObjectManager objects)
    {
        this.registry = registry;
        this.objects = objects;
    }

    public string Prefix => "coop.debug.issues.snare";
    public string Name => "find_giver";
    public string Description => "Finds a free gang leader and merchant and prints the give command.";
    public CoopCommandSide Side => CoopCommandSide.Server;
    public IExpectedArgs[] ExpectedArgs { get; } = Array.Empty<IExpectedArgs>();

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (!registry.TryGet(typeof(Issue), out var descriptor))
            return new CoopCommandResult(false, "Snare the Wealthy is disabled", "command_failed");

        var behavior = Campaign.Current.GetCampaignBehavior<Behavior>();
        string fallback = null;
        foreach (var town in Town.AllTowns.OrderByDescending(t => t.Settlement.StringId == "town_ES1"))
        {
            foreach (var giver in town.Settlement.Notables)
            {
                if (giver.Issue != null || giver.CurrentSettlement != town.Settlement ||
                    !descriptor.CreationCaptureStrategy.TryBuildDebugCapture(giver, out var capture) ||
                    !objects.TryGetId(giver, out var id)) continue;

                var output = $"town={town.Settlement.StringId} merchant={Encoding.UTF8.GetString(capture)}\n" +
                    $"coop.debug.issues.give {id} {typeof(Issue).Name}";
                if (behavior.ConditionsHold(giver)) return new CoopCommandResult(true, output);
                fallback ??= output;
            }
        }
        return fallback == null
            ? new CoopCommandResult(false, "No available gang leader and merchant", "command_failed")
            : new CoopCommandResult(true, "Debug offer only, no natural pair found. " + fallback);
    }
}
