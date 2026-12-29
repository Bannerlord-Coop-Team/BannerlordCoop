using Coop.Api.AutoSync;
using GameInterface.AutoSync;
using GameInterface.Services.Issues.Quests.NotableWantsDaughterFound.Patches;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;

namespace GameInterface.Services.Issues.Quests.NotableWantsDaughterFound;

/// <summary>Other players do not run the quest constructor but see the same heroes and town.</summary>
internal sealed class NotableWantsDaughterFoundSync : IAutoSync
{
    public NotableWantsDaughterFoundSync(AutoSyncRegistry registry)
    {
        registry.AddField<Hero>(nameof(Hero.HiddenInEncyclopedia));
        registry.AddTargetMethod(typeof(Hero), AccessTools.Method(typeof(NotableWantsDaughterFoundConstructorPatch),
            nameof(NotableWantsDaughterFoundConstructorPatch.SetHidden)));
        registry.AddTargetMethod(typeof(Hero), AccessTools.Method(typeof(NotableWantsDaughterFoundConstructorPatch),
            nameof(NotableWantsDaughterFoundConstructorPatch.SetCulture)));
        registry.AddTargetMethod(typeof(Town), AccessTools.Method(typeof(NotableWantsDaughterFoundProsperityPatches),
            nameof(NotableWantsDaughterFoundProsperityPatches.SetProsperity)));
    }
}
