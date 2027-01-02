using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.Locations;

/// <summary>Retain the owner's original native entries and behavior delegates until the mission ends.</summary>
public interface ILocationMissionCharacters
{
    IReadOnlyList<LocationMissionCharacterGroup> Groups { get; }
    IDisposable Capture(object owner, Func<bool> ongoing, Hero near = null);
    bool TryCapture(Location location, LocationCharacter entry);
    bool IsSpawning(LocationCharacter entry);
    bool Ready(object owner);
    bool WaitingForGroup(Hero target);
    void Remove(LocationMissionCharacterGroup group);
    void Clear();
}

/// <summary>One capture from a quest, spawned and removed together by the mission director.</summary>
public sealed class LocationMissionCharacterGroup
{
    internal readonly List<LocationCharacter> Entries = new();
    internal readonly List<Agent> Agents = new();
    internal object Owner;
    internal Func<bool> Ongoing;
    internal Hero Near;
    internal Location Location;
    internal LocationCharacter Spawning;
    internal float? Deadline;
}

/// <inheritdoc cref="ILocationMissionCharacters"/>
internal sealed class LocationMissionCharacters : ILocationMissionCharacters
{
    private readonly List<LocationMissionCharacterGroup> groups = new();
    private LocationMissionCharacterGroup capturing;

    public IReadOnlyList<LocationMissionCharacterGroup> Groups => groups;

    private sealed class Scope : IDisposable
    {
        private readonly LocationMissionCharacters service;
        private readonly LocationMissionCharacterGroup previous;

        public Scope(LocationMissionCharacters service, LocationMissionCharacterGroup group)
        {
            this.service = service;
            previous = service.capturing;
            service.capturing = group;
        }

        public void Dispose() => service.capturing = previous;
    }

    public IDisposable Capture(object owner, Func<bool> ongoing, Hero near = null)
    {
        // BeforeMissionOpened can run for an arena too. Only keep this opening's uncollected group.
        groups.RemoveAll(p => p.Owner == owner && p.Agents.Count == 0);
        return new Scope(this, new LocationMissionCharacterGroup { Owner = owner, Ongoing = ongoing, Near = near });
    }

    public bool TryCapture(Location location, LocationCharacter entry)
    {
        if (capturing == null || location == null || entry == null) return false;
        if (capturing.Location == null)
        {
            capturing.Location = location;
            groups.Add(capturing);
        }
        if (location != capturing.Location) return false;
        capturing.Entries.Add(entry);
        return true;
    }

    public bool IsSpawning(LocationCharacter entry)
    {
        if (entry == null) return false;
        foreach (var group in groups)
            if (group.Spawning == entry) return true;
        return false;
    }

    public bool Ready(object owner) => groups.Any(group => group.Owner == owner &&
        group.Location == CampaignMission.Current?.Location && group.Agents.Count == group.Entries.Count);

    public bool WaitingForGroup(Hero target) => target != null && groups.Any(group => group.Near == target &&
        group.Location == CampaignMission.Current?.Location && group.Agents.Count == 0);

    public void Remove(LocationMissionCharacterGroup group)
    {
        groups.Remove(group);
        foreach (var entry in group.Entries) group.Location._characterList?.Remove(entry);
    }

    public void Clear()
    {
        // The mission tears down its own agents. Only the location list can outlive the scene.
        while (groups.Count > 0) Remove(groups[groups.Count - 1]);
        capturing = null;
    }
}
