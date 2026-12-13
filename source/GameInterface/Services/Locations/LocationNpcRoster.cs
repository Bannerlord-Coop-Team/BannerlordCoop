using Common.Messaging;
using GameInterface.Services.Locations.Messages;
using TaleWorlds.CampaignSystem.Settlements.Locations;

namespace GameInterface.Services.Locations;

/// <summary>Removes one server NPC by roster id and publishes the confirmed removal.</summary>
public interface ILocationNpcRoster : IGameAbstraction
{
    bool TryRemoveMissionNpc(Location location, string entryId);
}

/// <inheritdoc cref="ILocationNpcRoster"/>
internal sealed class LocationNpcRoster : ILocationNpcRoster
{
    private readonly IMessageBroker messageBroker;

    public LocationNpcRoster(IMessageBroker messageBroker)
    {
        this.messageBroker = messageBroker;
    }

    public bool TryRemoveMissionNpc(Location location, string entryId)
    {
        var entry = SyncedLocationCharacters.FindById(location, entryId);
        if (entry == null || !location._characterList.Remove(entry)) return false;

        messageBroker.Publish(location,
            new LocationCharacterRemoved(location, entry.Character, entryId, agentAlreadyRemoved: true));
        return true;
    }
}
