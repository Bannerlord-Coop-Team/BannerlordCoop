using Common.Logging;
using GameInterface.Services.MapEvents.Extensions;
using Serilog;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.MapEvents;

namespace GameInterface.Services.Villages;

/// <summary>Routes a denied force-action Continue back to the active encounter.</summary>
public interface IClientForceActionDenialTracker
{
    /// <summary>[Client, game thread] Whether encounter init should suppress reopening the force-action menu during a denied Continue return.</summary>
    bool ShouldSuppressDeniedForceActionEncounterReturn(MapEvent mapEvent);
    /// <summary>[Client, game thread] Return to the encounter menu if still on a force-action menu for the open denied battle.</summary>
    void ReturnFromDeniedForceAction(MapEvent deniedMapEvent);
}

/// <inheritdoc cref="IClientForceActionDenialTracker"/>
internal sealed class ClientForceActionDenialTracker : IClientForceActionDenialTracker
{
    private static readonly ILogger Logger = LogManager.GetLogger<ClientForceActionDenialTracker>();
    private const string ForceSuppliesMenuId = "force_supplies_village";
    private const string ForceVolunteersMenuId = "force_volunteers_village";

    private MapEvent deniedForceActionEncounterReturn;

    public bool ShouldSuppressDeniedForceActionEncounterReturn(MapEvent mapEvent) =>
        mapEvent != null && ReferenceEquals(deniedForceActionEncounterReturn, mapEvent);

    public void ReturnFromDeniedForceAction(MapEvent deniedMapEvent)
    {
        var activeMapEvent = PlayerEncounter.Battle;
        if (!activeMapEvent.IsOpen() || !ReferenceEquals(activeMapEvent, deniedMapEvent))
        {
            Logger.Debug("Ignoring force-action denial for {MapEventId} after leaving its open encounter",
                deniedMapEvent.StringId);
            return;
        }

        var menuId = Campaign.Current.CurrentMenuContext?.GameMenu?.StringId;
        if (menuId != ForceSuppliesMenuId && menuId != ForceVolunteersMenuId)
        {
            Logger.Debug("Ignoring force-action denial for {MapEventId} on menu {MenuId}", deniedMapEvent.StringId, menuId);
            return;
        }

        // The encounter prefix reads this scope during synchronous menu initialization.
        using (new SuppressEncounterReopen(this, deniedMapEvent))
            GameMenu.SwitchToMenu("encounter");
    }

    /// <summary>Restores the previous suppression after the menu switch completes.</summary>
    private sealed class SuppressEncounterReopen : IDisposable
    {
        private readonly ClientForceActionDenialTracker tracker;
        private readonly MapEvent previous;

        public SuppressEncounterReopen(ClientForceActionDenialTracker tracker, MapEvent mapEvent)
        {
            this.tracker = tracker;
            previous = tracker.deniedForceActionEncounterReturn;
            tracker.deniedForceActionEncounterReturn = mapEvent;
        }

        public void Dispose() => tracker.deniedForceActionEncounterReturn = previous;
    }
}
