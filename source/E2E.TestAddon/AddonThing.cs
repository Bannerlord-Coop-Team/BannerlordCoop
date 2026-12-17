using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;

namespace E2E.TestAddon;

/// <summary>Stands in for a mod's own class, with an id from <see cref="AddonThingRegistry"/> and synced fields.</summary>
public class AddonThing
{
    public int Value;
    // A game struct protobuf only serializes through co-op's surrogate for it.
    public CampaignTime ChangedAt;

    // AutoSync patches this method, and a caller that inlines it would skip the patch.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void SetValue(int value, CampaignTime changedAt)
    {
        Value = value;
        ChangedAt = changedAt;
    }

    // AutoSync patches every method of a synced class, and Harmony can't patch a generic one, so the patch has to skip it.
    public T Echo<T>(T value) => value;
}
