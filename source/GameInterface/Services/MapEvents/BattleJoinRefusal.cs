using Common;
using Common.Messaging;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.MobileParties.Messages.Behavior;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MapEvents;

/// <summary>[Server] What happens to a party that is refused a battle.</summary>
internal static class BattleJoinRefusal
{
    /// <summary>Takes the party off a side that doesn't list it yet. An AI party is also held; a player's party keeps its own
    /// orders.</summary>
    internal static void Release(MapEventSide side, PartyBase party)
    {
        if (party?._mapEventSide == side)
            party._mapEventSide = null;

        if (party?.MobileParty?.IsPlayerParty() == false)
            Hold(party.MobileParty);
    }

    /// <summary>Stops the party on the map, for the clients too.</summary>
    internal static void Hold(MobileParty party)
    {
        if (ModInformation.IsClient)
            return;

        if (party?.Ai == null)
            return;

        party.SetMoveModeHold();
        MessageBroker.Instance.Publish(party.Ai, new PartyBehaviorChangeAttempted(party));
    }
}
