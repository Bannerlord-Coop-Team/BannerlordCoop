using Coop.Api.Commands;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using System;
using System.Linq;
using TaleWorlds.CampaignSystem.Settlements;
using Issue = TaleWorlds.CampaignSystem.Issues.LandlordNeedsAccessToVillageCommonsIssueBehavior.LandlordNeedsAccessToVillageCommonsIssue;

namespace GameInterface.Services.Issues.Quests.LandlordNeedsAccessToVillageCommons.Commands;

/// <summary>Finds a usable pair of villages in this save and prints the exact give command.</summary>
internal class VillageCommonsFindGiverCoopCommand : ICoopCommand
{
    private readonly IQuestTypeRegistry registry;
    private readonly IObjectManager objects;

    public VillageCommonsFindGiverCoopCommand(IQuestTypeRegistry registry, IObjectManager objects)
    {
        this.registry = registry;
        this.objects = objects;
    }

    public string Prefix => "coop.debug.issues.village_commons";
    public string Name => "find_giver";
    public string Description => "Finds a rural notable and a pasture, preferring Danustica's villages.";
    public CoopCommandSide Side => CoopCommandSide.Server;
    public IExpectedArgs[] ExpectedArgs { get; } = Array.Empty<IExpectedArgs>();

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (!registry.TryGet(typeof(Issue), out var descriptor))
            return new CoopCommandResult(false, "Village Commons is disabled", "command_failed");

        foreach (var village in Village.All.OrderByDescending(candidate => candidate.Bound?.StringId == "town_ES1"))
        {
            if (village.Bound?.Town == null || village.Bound.Town.Security > 90 ||
                village.Settlement.IsUnderRaid || village.Settlement.IsRaided) continue;
            foreach (var giver in village.Settlement.Notables)
            {
                if (giver.Issue != null || giver.CurrentSettlement != village.Settlement ||
                    !descriptor.CreationCaptureStrategy.TryBuildDebugCapture(giver, out var capture) ||
                    !objects.TryGetId(giver, out var id)) continue;

                var target = System.Text.Encoding.UTF8.GetString(capture);
                if (!objects.TryGetObject<Settlement>(target, out var pasture)) continue;
                var headman = pasture.Notables.First(hero => hero.IsHeadman);
                if (!objects.TryGetId(headman, out var headmanId)) continue;
                return new CoopCommandResult(true,
                    $"giver={village.Settlement.Name} ({village.Settlement.StringId}) pasture={pasture.Name} ({target}) " +
                    $"headman={headmanId}\ncoop.debug.issues.give {id} {typeof(Issue).Name}");
            }
        }
        return new CoopCommandResult(false, "No available rural notable with a pasture", "command_failed");
    }
}
