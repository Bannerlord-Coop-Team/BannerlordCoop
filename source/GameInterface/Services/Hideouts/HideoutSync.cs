using GameInterface.AutoSync;
using Coop.Api.AutoSync;
using GameInterface.Services.Hideouts.Patches;
using HarmonyLib;
using TaleWorlds.CampaignSystem.Settlements;

namespace GameInterface.Services.Hideouts
{
    internal class HideoutSync : IAutoSync
    {
        public HideoutSync(AutoSyncRegistry autoSyncBuilder, IAutoSyncPatchCollector collector)
        {
            autoSyncBuilder.AddField(AccessTools.Field(typeof(Hideout), nameof(Hideout._nextPossibleAttackTime)));

            // Queue after AutoSync's setter patch so the compiled method cannot inline the unpatched IsVisible setter.
            BanditHideoutRevealPatch.AddPatches(collector);
        }
    }
}
