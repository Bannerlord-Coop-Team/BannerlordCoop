using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.MobileParties.Data;

public interface IPartyPositionAuthority
{
    /// <summary>Whether a client takes the server's position for a party instead of simulating it.</summary>
    bool TakesServerPosition(bool isHolding, CampaignVec2 current, CampaignVec2 authoritative);
}

internal sealed class PartyPositionAuthority : IPartyPositionAuthority
{
    // A moving party is simulated locally; only a holding party or a land/sea crossing needs the server's position.
    public bool TakesServerPosition(bool isHolding, CampaignVec2 current, CampaignVec2 authoritative) =>
        isHolding || current.IsOnLand != authoritative.IsOnLand;
}
