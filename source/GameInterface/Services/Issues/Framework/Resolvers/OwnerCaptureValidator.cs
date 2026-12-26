using GameInterface.Services.Issues.Framework.Interface;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.Core;

namespace GameInterface.Services.Issues.Framework.Resolvers;

internal class OwnerCaptureValidator : IOwnerCaptureValidator
{
    public bool WasCapturedLosingThisAssault(Hero owner, MapEvent mapEvent)
    {
        if (owner?.IsPrisoner != true)
        {
            return false;
        }

        var captor = owner.PartyBelongedToAsPrisoner;

        return captor != null &&
            captor.MapEvent == mapEvent &&
            captor.Side == BattleSideEnum.Defender &&
            mapEvent.DefeatedSide == BattleSideEnum.Attacker &&
            owner.CaptivityStartTime >= mapEvent.BattleStartTime;
    }
}
