using Common.Messaging;
using GameInterface.Services.Players.Data;

namespace Coop.Core.Server.Services.Players.Messages;

/// <summary>Signals on the game thread that a player's party should be parked if nobody is connected for it.</summary>
internal readonly struct OfflinePlayerPartyParkingRequested : IEvent
{
    public Player Player { get; }
    public string Reason { get; }

    public OfflinePlayerPartyParkingRequested(Player player, string reason)
    {
        Player = player;
        Reason = reason;
    }
}
