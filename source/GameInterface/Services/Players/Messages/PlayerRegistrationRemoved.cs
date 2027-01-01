using Coop.Api.Messaging;

namespace GameInterface.Services.Players.Messages;

/// <summary>Published after a player's registration and controlled-object markers are removed.</summary>
public readonly struct PlayerRegistrationRemoved : IEvent
{
    public readonly string ControllerId;
    public readonly string CharacterId;

    public PlayerRegistrationRemoved(string controllerId, string characterId)
    {
        ControllerId = controllerId;
        CharacterId = characterId;
    }
}
