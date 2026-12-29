using Coop.Api.AutoSync;
using GameInterface.AutoSync;
using GameInterface.Services.Issues.Quests.FamilyFeud.Patches;
using HarmonyLib;
using TaleWorlds.CampaignSystem.Settlements;

namespace GameInterface.Services.Issues.Quests.FamilyFeud;

/// <summary>Register the prosperity write for both the mission result and the native campaign endings.</summary>
internal sealed class FamilyFeudSync : IAutoSync
{
    public FamilyFeudSync(AutoSyncRegistry registry)
    {
        registry.AddTargetMethod(typeof(Town), AccessTools.Method(typeof(FamilyFeudProsperityPatches),
            nameof(FamilyFeudProsperityPatches.SetProsperity)));
    }
}
