using GameInterface.Services.Locations;
using SandBox.Missions.MissionLogics;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.MountAndBlade;

namespace Missions.Locations;

/// <summary>Runs the native spawn for one mission character without capturing it as town population.</summary>
public interface ILocationMissionCharacterSpawner
{
    Agent Spawn(LocationMissionCharacterGroup group, LocationCharacter entry);
}

/// <inheritdoc cref="ILocationMissionCharacterSpawner"/>
internal sealed class LocationMissionCharacterSpawner : ILocationMissionCharacterSpawner
{
    private readonly ILocationNpcAuthorityState authority;

    public LocationMissionCharacterSpawner(ILocationNpcAuthorityState authority)
    {
        this.authority = authority;
    }

    public Agent Spawn(LocationMissionCharacterGroup group, LocationCharacter entry)
    {
        var handler = Mission.Current.GetMissionBehavior<MissionAgentHandler>();
        using var scope = authority.SuppressCapture();
        // Only this exact entry bypasses the guest's native population suppression.
        group.Location._characterList ??= new List<LocationCharacter>();
        group.Location._characterList.Add(entry);
        group.Spawning = entry;
        try
        {
            return handler.SpawnDefaultLocationCharacter(entry);
        }
        finally
        {
            group.Spawning = null;
        }
    }
}
