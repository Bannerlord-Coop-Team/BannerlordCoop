using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Settlements;

namespace GameInterface.Services.Villages.Data;

/// <summary>
/// Captures the force-action <see cref="MapEvent"/> and its <see cref="Settlement"/> when a battle winner is set,
/// before teardown clears the encounter or promotes another attacker as leader.
/// </summary>
internal sealed class ForceActionReentrySnapshot
{
    public ForceActionReentrySnapshot(MapEvent mapEvent, Settlement settlement)
    {
        MapEvent = mapEvent;
        Settlement = settlement;
    }

    public MapEvent MapEvent { get; }
    public Settlement Settlement { get; }
}
