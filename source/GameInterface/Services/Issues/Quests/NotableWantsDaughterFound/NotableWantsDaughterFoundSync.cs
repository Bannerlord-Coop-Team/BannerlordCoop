using Coop.Api.AutoSync;
using GameInterface.AutoSync;
using GameInterface.Services.Issues.Quests.NotableWantsDaughterFound.Patches;
using HarmonyLib;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.Issues.Quests.NotableWantsDaughterFound;

/// <summary>Other players do not run the quest constructor but see the same heroes.</summary>
internal sealed class NotableWantsDaughterFoundSync : IAutoSync
{
    public NotableWantsDaughterFoundSync(AutoSyncRegistry registry)
    {
        registry.AddTargetMethod(typeof(Hero), AccessTools.Method(typeof(NotableWantsDaughterFoundConstructorPatch),
            nameof(NotableWantsDaughterFoundConstructorPatch.SetHidden)));
        registry.AddTargetMethod(typeof(Hero), AccessTools.Method(typeof(NotableWantsDaughterFoundConstructorPatch),
            nameof(NotableWantsDaughterFoundConstructorPatch.SetCulture)));
    }
}
