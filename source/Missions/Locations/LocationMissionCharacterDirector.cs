using Common.Logging;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.Locations;
using GameInterface.Services.Locations.Hosting;
using GameInterface.Services.ObjectManager;
using SandBox.Missions.MissionLogics;
using Serilog;
using System;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.MountAndBlade;

namespace Missions.Locations;

/// <summary>Spawns the owner's mission characters together and releases them through the party despawn path.</summary>
internal sealed class LocationMissionCharacterDirector
{
    private const float SpawnTimeoutSeconds = 15f;
    private static readonly ILogger Logger = LogManager.GetLogger<LocationMissionCharacterDirector>();
    private readonly ILocationMissionCharacters characters;
    private readonly ILocationMissionCharacterSpawner spawner;
    private readonly ILocationSession session;
    private readonly ILocationHostRegistry hosts;
    private readonly IObjectManager objects;
    private readonly Func<Agent, bool> register;
    private readonly Action<Agent> remove;

    public LocationMissionCharacterDirector(ILocationMissionCharacters characters, ILocationMissionCharacterSpawner spawner,
        ILocationSession session, ILocationHostRegistry hosts, IObjectManager objects,
        Func<Agent, bool> register, Action<Agent> remove)
    {
        this.characters = characters;
        this.spawner = spawner;
        this.session = session;
        this.hosts = hosts;
        this.objects = objects;
        this.register = register;
        this.remove = remove;
    }

    public bool Contains(Agent agent)
    {
        var groups = characters.Groups;
        for (int i = 0; i < groups.Count; i++)
            if (groups[i].Agents.Contains(agent)) return true;
        return false;
    }

    public void Clear() => characters.Clear();

    internal enum Step { Wait, Spawn, Release, AssignmentTimeout, MissingNotable }

    internal static Step NextStep(bool ongoing, bool spawned, bool fighting, bool assigned, bool nearReady, bool expired)
    {
        // Let the native fight callback finish using its participants before removing them.
        if (!ongoing) return spawned && fighting ? Step.Wait : Step.Release;
        if (spawned) return Step.Wait;
        if (!assigned) return expired ? Step.AssignmentTimeout : Step.Wait;
        if (!nearReady) return expired ? Step.MissingNotable : Step.Wait;
        return Step.Spawn;
    }

    /// <returns>True if a complete group needs to be announced to peers.</returns>
    public bool Tick()
    {
        var groups = characters.Groups;
        if (groups.Count == 0 || Mission.Current == null || CampaignMission.Current?.Location == null) return false;

        bool announce = false;
        for (int i = groups.Count - 1; i >= 0; i--)
            announce |= Advance(groups[i]);
        return announce;
    }

    private bool Advance(LocationMissionCharacterGroup group)
    {
        var mission = Mission.Current;
        bool ongoing = group.Location == CampaignMission.Current.Location && group.Ongoing();
        bool spawned = group.Agents.Count > 0;
        bool fighting = !ongoing && spawned && mission.GetMissionBehavior<MissionFightHandler>()?.IsThereActiveFight() == true;
        // Host election already checks settlement membership. Wait for this visit's assignment, including guests.
        bool assigned = ongoing && !spawned && session.HasInstance && hosts.TryGet(session.InstanceId, out var assignment) &&
            (session.IsOwn(assignment.HostControllerId) || assignment.SuccessorControllerIds.Contains(session.OwnControllerId));
        var anchor = assigned && group.Near != null
            ? mission.Agents.FirstOrDefault(a => a.Character == group.Near.CharacterObject && a.IsActive())
            : null;
        group.Deadline ??= mission.CurrentTime + SpawnTimeoutSeconds;
        switch (NextStep(ongoing, spawned, fighting, assigned, group.Near == null || anchor != null,
            mission.CurrentTime >= group.Deadline.Value))
        {
            case Step.Wait:
                return false;
            case Step.Release:
                break;
            case Step.AssignmentTimeout:
                Logger.Warning("[LocationSync] Timed out waiting for mission character owner in assignment for {Instance}",
                    session.InstanceId);
                break;
            case Step.MissingNotable:
                Logger.Warning("[LocationSync] Mission characters in {Instance} timed out waiting for notable {Notable}",
                    session.InstanceId, group.Near.StringId);
                break;
            case Step.Spawn:
                try
                {
                    if (TrySpawn(group, anchor)) return true;
                }
                catch (Exception ex)
                {
                    Logger.Error(ex, "[LocationSync] Unexpected error spawning mission characters in {Instance}", session.InstanceId);
                }
                break;
        }
        Release(group);
        return false;
    }

    private bool TrySpawn(LocationMissionCharacterGroup group, Agent anchor)
    {
        var mission = Mission.Current;
        foreach (var entry in group.Entries)
        {
            var character = entry.Character;
            if (!objects.TryGetIdWithLogging(character, out _)) return false;
            if (character.IsHero && (!character.HeroObject.IsAlive || character.HeroObject.IsPlayerHero()))
            {
                Logger.Warning("[LocationSync] Refusing dead or player hero {Hero} as a mission character in {Instance}",
                    character.StringId, session.InstanceId);
                return false;
            }
            if (character.IsHero && mission.Agents.Any(a => a.Character == character && a.IsActive()))
            {
                Logger.Warning("[LocationSync] Mission hero {Hero} is already present in {Instance}", character.StringId, session.InstanceId);
                return false;
            }

            var agent = spawner.Spawn(group, entry);
            if (agent == null)
            {
                Logger.Warning("[LocationSync] No spawn point for mission character {Character} in {Instance}",
                    character.StringId, session.InstanceId);
                return false;
            }
            group.Agents.Add(agent);
            if (anchor != null)
                agent.TeleportToPosition(mission.GetRandomPositionAroundPoint(anchor.Position, 1.5f, 4f));
        }

        foreach (var agent in group.Agents)
        {
            if (register(agent)) continue;
            Logger.Warning("[LocationSync] Failed to register mission character {Character} in {Instance}",
                agent.Character?.StringId, session.InstanceId);
            return false;
        }
        return true;
    }

    private void Release(LocationMissionCharacterGroup group)
    {
        characters.Remove(group);
        foreach (var agent in group.Agents)
        {
            if (agent._isDeleted) continue;
            remove(agent);
            if (agent.IsActive()) agent.FadeOut(false, false);
        }
    }
}
