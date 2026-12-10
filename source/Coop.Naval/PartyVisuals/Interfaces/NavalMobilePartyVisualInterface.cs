using GameInterface.Services;
using NavalDLC.View.Map.Managers;
using NavalDLC.View.Map.Visuals;
using SandBox.View;
using TaleWorlds.CampaignSystem.Party;

namespace Coop.Naval.PartyVisuals.Interfaces;

internal interface INavalMobilePartyVisualInterface : IGameAbstraction
{
    /// <summary>
    /// The naval visual of the party, when a campaign map view exists (none on a headless instance or before the map loads).
    /// </summary>
    bool TryGetNavalVisual(MobileParty party, out NavalMobilePartyVisual visual);
}

internal class NavalMobilePartyVisualInterface : INavalMobilePartyVisualInterface
{
    public bool TryGetNavalVisual(MobileParty party, out NavalMobilePartyVisual visual)
    {
        visual = null;
        var visualManager = SandBoxViewSubModule._instance?._sandBoxViewVisualManager;
        if (visualManager == null || party.Party == null) return false;

        var navalVisualManager = visualManager.GetEntityComponent<NavalMobilePartyVisualManager>();
        if (navalVisualManager == null) return false;

        return navalVisualManager._partiesAndVisuals.TryGetValue(party.Party, out visual);
    }
}
