using Common.Logging;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.Locations.Messages;
using GameInterface.Services.Locations.Patches;
using GameInterface.Services.ObjectManager;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements.Locations;

namespace GameInterface.Services.Locations;

/// <summary>Temporary characters requested by a player entering a shared location.</summary>
public interface ILocationMissionCharacters
{
    IDisposable Capture();
    bool TryCapture(Location location, LocationCharacter entry);
    LocationCharacterData[] Collect(Location location);
    LocationCharacter Original(string entryId);
    bool WaitingForAgents(Location location);
    void ClearClient();
    void AddOnServer(string instanceId, string controllerId, Location location, LocationCharacterData[] entries);
    void RemoveOnServer(string instanceId, string controllerId, bool empty);
}

/// <summary>Keep the caller's exact origins for dialog matching regardless of whether the puppet or the roster arrives first.</summary>
internal sealed class LocationMissionCharacters : ILocationMissionCharacters
{
    private static readonly ILogger Logger = LogManager.GetLogger<LocationMissionCharacters>();
    private readonly IObjectManager objectManager;
    private readonly ILocationNpcRoster roster;
    private readonly Dictionary<string, (Location Location, LocationCharacter Entry)> originals = new();
    private readonly Dictionary<(string Instance, string Controller), List<(Location Location, LocationCharacter Entry)>> visits = new();
    private bool capturing;

    public LocationMissionCharacters(IObjectManager objectManager, ILocationNpcRoster roster)
    {
        this.objectManager = objectManager;
        this.roster = roster;
    }

    public IDisposable Capture() => new CaptureScope(this);

    /// <summary>Only capture the placement listener itself, never ambient population or an unrelated add.</summary>
    private sealed class CaptureScope : IDisposable
    {
        private readonly LocationMissionCharacters owner;
        private readonly bool previous;

        public CaptureScope(LocationMissionCharacters owner)
        {
            this.owner = owner;
            previous = owner.capturing;
            owner.capturing = true;
        }

        public void Dispose() => owner.capturing = previous;
    }

    public bool TryCapture(Location location, LocationCharacter entry)
    {
        if (!capturing) return false;
        if (originals.Values.Any(item => item.Entry == entry)) return true;

        // Several characters can have the same template. Keep a different id for each placement.
        originals.Add(Guid.NewGuid().ToString("N"), (location, entry));
        return true;
    }

    public LocationCharacterData[] Collect(Location location)
    {
        if (originals.Count == 0 || location == null) return null;
        if (!objectManager.TryGetIdWithLogging(location, out var locationId)) return null;

        var entries = new List<LocationCharacterData>();
        foreach (var pair in originals)
        {
            if (pair.Value.Location != location) continue;
            if (LocationCharacterFactory.TryCreateData(objectManager, locationId, pair.Value.Entry, pair.Key, out var data))
                entries.Add(data);
            else
                Logger.Warning("[LocationNpc] Missing character id for {Character}", pair.Value.Entry.Character.StringId);
        }
        return entries.ToArray();
    }

    public LocationCharacter Original(string entryId)
        => entryId != null && originals.TryGetValue(entryId, out var original) ? original.Entry : null;

    public bool WaitingForAgents(Location location)
        => originals.Values.Any(item => item.Location == location && !LocationCharacterGuardPatches.IsBoundToLiveAgent(item.Entry));

    public void ClearClient() => originals.Clear();

    public void AddOnServer(string instanceId, string controllerId, Location location, LocationCharacterData[] entries)
    {
        var key = (instanceId, controllerId);
        if (!visits.TryGetValue(key, out var placed))
            visits.Add(key, placed = new List<(Location, LocationCharacter)>());
        foreach (var data in entries)
        {
            if (placed.Any(item => roster.GetEntryId(item.Entry) == data.EntryId)) continue;
            if (!objectManager.TryGetObjectWithLogging(data.CharacterId, out CharacterObject character)) continue;
            if (character.IsHero && (character.HeroObject.IsPlayerHero() ||
                location._ownerComplex?.GetLocationOfCharacter(character.HeroObject) != null)) continue;

            var entry = LocationCharacterFactory.Create(character, null, null, data.SpawnTag, data.ActionSetCode,
                data.BehaviorsMethodName, data.CharacterRelation, data.FixedLocation, data.UseCivilianEquipment);
            roster.Register(entry, data.EntryId);
            // The normal roster patch broadcasts the add. An already running host spawns it through ChangeLocation.
            location.AddCharacter(entry);
            placed.Add((location, entry));
        }
    }

    public void RemoveOnServer(string instanceId, string controllerId, bool empty)
    {
        foreach (var key in visits.Keys.Where(k => k.Instance == instanceId && (empty || k.Controller == controllerId)).ToArray())
        {
            foreach (var item in visits[key])
            {
                if (item.Location.GetCharacterList().Contains(item.Entry))
                    item.Location.RemoveLocationCharacter(item.Entry);
                roster.Unregister(item.Entry);
            }
            visits.Remove(key);
        }
    }
}
