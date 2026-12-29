using Helpers;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;

namespace GameInterface.Services.AnchorPoints.Interfaces;

/// <summary>
/// Server-only: anchors a party's fleet at a port, and clears the anchor once the fleet is gone.
/// </summary>
public interface IAnchorPointInterface : IGameAbstraction
{
    /// <summary>
    /// Anchors the fleet of a party that has ships but no anchor at <paramref name="port"/>, like vanilla's ship purchase.
    /// </summary>
    void AnchorUnanchoredFleet(MobileParty party, Settlement port);

    /// <summary>
    /// Anchors the fleet of a party on land that has ships but no anchor at the nearest port.
    /// </summary>
    void AnchorUnanchoredFleetAtNearestPort(MobileParty party);

    /// <summary>
    /// Clears the anchor of a party that no longer has any ships.
    /// </summary>
    void ResetAnchorIfNoShips(MobileParty party);
}

/// <inheritdoc cref="IAnchorPointInterface"/>
public class AnchorPointInterface : IAnchorPointInterface
{
    public void AnchorUnanchoredFleet(MobileParty party, Settlement port)
    {
        if (party.Ships.Count == 0 || party.Anchor.IsValid) return;

        party.Anchor.Settlement = port;
    }

    public void AnchorUnanchoredFleetAtNearestPort(MobileParty party)
    {
        // A fleet at sea sails with its party, so only a party on land needs a port.
        if (party.IsCurrentlyAtSea || party.Ships.Count == 0 || party.Anchor.IsValid) return;

        var port = SettlementHelper.FindNearestSettlementToMobileParty(party, MobileParty.NavigationType.All, settlement => settlement.HasPort);
        if (port != null) party.Anchor.Settlement = port;
    }

    public void ResetAnchorIfNoShips(MobileParty party)
    {
        if (party.Ships.Count > 0 || !party.Anchor.IsValid) return;

        party.Anchor.ResetPosition();
    }
}
