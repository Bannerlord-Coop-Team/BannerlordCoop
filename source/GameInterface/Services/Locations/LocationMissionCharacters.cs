using Common.Logging;
using GameInterface.Services.Locations.Conversations;
using GameInterface.Services.ObjectManager;
using SandBox.Missions.MissionLogics;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.Locations;

/// <summary>Mission-only characters use the player's lifetime and their original native behavior delegates.</summary>
public interface ILocationMissionCharacters
{
    IDisposable Capture(object owner, Func<bool> ongoing, Hero near = null);
    bool TryCapture(Location location, LocationCharacter entry);
    bool IsSpawning(LocationCharacter entry);
    bool Ready(object owner);
    bool WaitingForGroup(Hero target);
    void Reply(Guid requestId, bool approved);
    void Tick(Action<Guid, string[]> request, Action<Agent> register, Action<Agent> remove);
    void Clear();
}

internal sealed class LocationMissionCharacters : ILocationMissionCharacters
{
    private static readonly ILogger Logger = LogManager.GetLogger<LocationMissionCharacters>();
    private readonly IObjectManager objects;
    private readonly ILocationNpcAuthorityState authority;
    private readonly ILocationConversationAgentGuard conversations;
    private readonly List<Placement> placements = new();
    private Placement capturing;
    private LocationCharacter spawning;

    private sealed class Placement
    {
        public readonly Guid Id = Guid.NewGuid();
        public readonly List<LocationCharacter> Entries = new();
        public readonly List<Agent> Agents = new();
        public object Owner;
        public Func<bool> Ongoing;
        public Hero Near;
        public Location Location;
        public float? Deadline;
        public bool? Approved;
    }

    public LocationMissionCharacters(IObjectManager objects, ILocationNpcAuthorityState authority,
        ILocationConversationAgentGuard conversations)
    {
        this.objects = objects;
        this.authority = authority;
        this.conversations = conversations;
    }

    private sealed class Scope : IDisposable
    {
        private readonly LocationMissionCharacters service;
        private readonly Placement previous;

        public Scope(LocationMissionCharacters service, Placement placement)
        {
            this.service = service;
            previous = service.capturing;
            service.capturing = placement;
        }

        public void Dispose() => service.capturing = previous;
    }

    public IDisposable Capture(object owner, Func<bool> ongoing, Hero near = null)
    {
        // BeforeMissionOpened can run for an arena too. Only keep this opening's uncollected group.
        placements.RemoveAll(p => p.Owner == owner && p.Agents.Count == 0);
        return new Scope(this, new Placement { Owner = owner, Ongoing = ongoing, Near = near });
    }

    public bool TryCapture(Location location, LocationCharacter entry)
    {
        if (capturing == null || location == null || entry == null) return false;
        if (capturing.Location == null)
        {
            capturing.Location = location;
            placements.Add(capturing);
        }
        if (location != capturing.Location) return false;
        capturing.Entries.Add(entry);
        return true;
    }

    public bool IsSpawning(LocationCharacter entry) => entry != null && entry == spawning;

    public bool Ready(object owner) => placements.Any(p => p.Owner == owner &&
        p.Location == CampaignMission.Current?.Location && p.Agents.Count == p.Entries.Count);

    public bool WaitingForGroup(Hero target) => target != null && placements.Any(p => p.Near == target &&
        p.Location == CampaignMission.Current?.Location && p.Agents.Count == 0);

    public void Reply(Guid requestId, bool approved)
    {
        var placement = placements.Find(p => p.Id == requestId);
        if (placement != null) placement.Approved = approved;
    }

    public void Tick(Action<Guid, string[]> request, Action<Agent> register, Action<Agent> remove)
    {
        if (placements.Count == 0) return;
        var mission = Mission.Current;
        var location = CampaignMission.Current?.Location;
        if (mission == null || location == null) return;

        for (int i = placements.Count - 1; i >= 0; i--)
        {
            var group = placements[i];
            if (!group.Ongoing() || group.Location != location)
            {
                // Let the native end callback finish using the participants before removing them.
                if (group.Agents.Count > 0 && mission.GetMissionBehavior<MissionFightHandler>()?.IsThereActiveFight() == true)
                    continue;
                Release(group, remove);
                continue;
            }
            if (group.Agents.Count != 0) continue;
            if (group.Deadline == null)
            {
                var ids = new string[group.Entries.Count];
                bool complete = true;
                for (int j = 0; j < ids.Length; j++)
                    complete &= objects.TryGetIdWithLogging(group.Entries[j].Character, out ids[j]);
                group.Deadline = mission.CurrentTime + 15f;
                if (complete) request(group.Id, ids);
                else group.Approved = false;
            }

            if (group.Approved == false || mission.CurrentTime >= group.Deadline.Value)
            {
                Logger.Warning("[LocationNpc] Could not place group {Group} in {Location}, retry on re-entry", group.Id, location.StringId);
                Release(group, remove);
                continue;
            }
            if (group.Approved != true) continue;
            var anchor = group.Near == null ? null : mission.Agents.FirstOrDefault(a =>
                a.Character == group.Near.CharacterObject && a.IsActive());
            if (group.Near != null && anchor == null) continue;
            try
            {
                Spawn(group, anchor, register);
            }
            catch (Exception ex)
            {
                Logger.Warning(ex, "[LocationNpc] Discarding incomplete group {Group}, retry on re-entry", group.Id);
                Release(group, remove);
            }
        }
    }

    private void Spawn(Placement group, Agent anchor, Action<Agent> register)
    {
        var mission = Mission.Current;
        var handler = mission.GetMissionBehavior<MissionAgentHandler>();
        group.Location._characterList ??= new List<LocationCharacter>();
        using (authority.SuppressCapture())
        {
            foreach (var entry in group.Entries)
            {
                // This exact entry belongs only to this mission. Never replace a campaign hero entry.
                if (entry.Character.IsHero && mission.Agents.Any(a => a.Character == entry.Character && a.IsActive()))
                    throw new InvalidOperationException("The requested hero is already present");
                group.Location._characterList.Add(entry);
                spawning = entry;
                try
                {
                    var agent = handler.SpawnDefaultLocationCharacter(entry);
                    if (agent == null) throw new InvalidOperationException("No usable spawn point");
                    group.Agents.Add(agent);
                    if (anchor != null)
                        agent.TeleportToPosition(mission.GetRandomPositionAroundPoint(anchor.Position, 1.5f, 4f));
                }
                finally
                {
                    spawning = null;
                }
            }
        }
        foreach (var agent in group.Agents) register(agent);
    }

    private void Release(Placement group, Action<Agent> remove)
    {
        placements.Remove(group);
        foreach (var entry in group.Entries) group.Location._characterList?.Remove(entry);
        foreach (var agent in group.Agents)
        {
            if (agent._isDeleted) continue;
            conversations.EndConversationWithAgent(agent);
            remove(agent);
            if (agent.IsActive()) agent.FadeOut(false, false);
        }
    }

    public void Clear()
    {
        // The mission tears down its own agents. Only the location list can outlive the scene.
        foreach (var group in placements)
            foreach (var entry in group.Entries) group.Location._characterList?.Remove(entry);
        placements.Clear();
        capturing = null;
    }
}
