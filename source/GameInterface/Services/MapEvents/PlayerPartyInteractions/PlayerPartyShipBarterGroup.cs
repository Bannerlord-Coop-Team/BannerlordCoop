using TaleWorlds.CampaignSystem.BarterSystem;

namespace GameInterface.Services.MapEvents.PlayerPartyInteractions;

// Gives player trade ships their own Ships column.
internal class PlayerPartyShipBarterGroup : BarterGroup
{
    public override float AIDecisionWeight => 1f;
}
