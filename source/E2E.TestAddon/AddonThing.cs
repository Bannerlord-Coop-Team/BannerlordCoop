using System.Runtime.CompilerServices;

namespace E2E.TestAddon;

/// <summary>Stands in for a mod's own class, with an id from <see cref="AddonThingRegistry"/> and a synced field.</summary>
public class AddonThing
{
    public int Value;

    // AutoSync patches this method, and a caller that inlines it would skip the patch.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void SetValue(int value)
    {
        Value = value;
    }
}
