using TaleWorlds.CampaignSystem.BarterSystem;

namespace GameInterface.Services.MapEvents.PlayerPartyInteractions;

// Gives player trade troops their own Troops column instead of filling Misc.
internal class PlayerPartyTroopBarterGroup : BarterGroup
{
    public override float AIDecisionWeight => 1f;
}
