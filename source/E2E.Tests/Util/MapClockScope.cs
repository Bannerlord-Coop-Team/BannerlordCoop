using HarmonyLib;
using TaleWorlds.CampaignSystem;

namespace E2E.Tests.Util;

/// <summary>
/// The test bootstrap pins CampaignTime.Now, but Hero.Age and the map read the map time tracker. Puts both on the
/// tracker's clock until disposed.
/// </summary>
internal sealed class MapClockScope : IDisposable
{
    private readonly Harmony harmony = new($"map-clock.{Guid.NewGuid():N}");

    public MapClockScope()
    {
        harmony.Patch(AccessTools.PropertyGetter(typeof(CampaignTime), nameof(CampaignTime.Now)),
            postfix: new HarmonyMethod(typeof(MapClockScope), nameof(ProvideCampaignTime)));
    }

    public void Dispose() => harmony.UnpatchAll(harmony.Id);

    private static void ProvideCampaignTime(ref CampaignTime __result) => __result = Campaign.Current.MapTimeTracker.Now;
}
