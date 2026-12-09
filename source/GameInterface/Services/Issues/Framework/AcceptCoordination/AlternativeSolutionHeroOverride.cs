using System;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.Issues.Framework.AcceptCoordination;

/// <summary>
/// Makes the vanilla alternative solution hero return the companion a player picked on this
/// thread, so the server scales the required troops by it before the sent troops are applied.
/// </summary>
internal sealed class AlternativeSolutionHeroOverride : IDisposable
{
    [ThreadStatic]
    private static Hero current;

    [ThreadStatic]
    private static bool active;

    private readonly Hero previous;
    private readonly bool wasActive;

    public AlternativeSolutionHeroOverride(Hero hero)
    {
        previous = current;
        wasActive = active;
        current = hero;
        active = true;
    }

    public static bool TryGet(out Hero hero)
    {
        hero = current;
        return active;
    }

    public void Dispose()
    {
        current = previous;
        active = wasActive;
    }
}
