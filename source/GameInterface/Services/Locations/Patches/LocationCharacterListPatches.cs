using Common;
using Common.Logging;
using Common.Messaging;
using GameInterface.Policies;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.Locations.Messages;
using HarmonyLib;
using SandBox.Missions.MissionLogics.Towns;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.Locations.Patches;

/// <summary>Patches the <see cref="Location"/> character list. The server broadcasts roster changes except
/// player hero adds; clients block server-owned hero changes but keep their own companions and ambience, and the
/// elected mission host requests synced NPC removals by entry id.</summary>
[HarmonyPatch(typeof(Location))]
internal class LocationCharacterListPatches
{
    private static readonly ILogger Logger = LogManager.GetLogger<Location>();

    [HarmonyPatch(nameof(Location.AddCharacter))]
    [HarmonyPrefix]
    static bool AddCharacterPrefix(Location __instance, LocationCharacter locationCharacter)
    {
        if (CallOriginalPolicy.IsOriginalAllowed()) return true;
        if (locationCharacter?.Character == null) return true;

        if (ModInformation.IsClient)
        {
            if (ContainerProvider.TryResolve<ILocationMissionCharacters>(out var missionCharacters) &&
                missionCharacters.TryCapture(__instance, locationCharacter)) return false;

            if (locationCharacter.Character.IsHero == false ||
                LocationCharacterGuardPatches.IsLocalPlayerPartyCharacter(locationCharacter)) return true;

            // Expected during normal client visits; the synced entry arrives from the server instead.
            Logger.Debug("Client add of hero {Hero} to location {Location} blocked",
                locationCharacter.Character.StringId, __instance.StringId);
            return false;
        }

        // Players are represented inside interiors by the P2P mission layer, not the location roster.
        // Keep the server's own roster intact (return true) but don't broadcast the add, so clients
        // never spawn a frozen roster duplicate beside the P2P agent.
        if (locationCharacter.Character.IsHero && locationCharacter.Character.HeroObject?.IsPlayerHero() == true)
        {
            return true;
        }

        if (!ContainerProvider.TryResolve<ILocationNpcRoster>(out var roster)) return true;
        var entryId = roster.AssignEntryId(locationCharacter);
        MessageBroker.Instance.Publish(__instance,
            LocationCharacterFactory.CreateAddedEvent(__instance, locationCharacter, entryId));

        return true;
    }

    [HarmonyPatch(nameof(Location.RemoveLocationCharacter))]
    [HarmonyPrefix]
    static bool RemoveLocationCharacterPrefix(Location __instance, LocationCharacter locationCharacter)
    {
        if (CallOriginalPolicy.IsOriginalAllowed()) return true;
        if (locationCharacter?.Character == null) return true;

        if (ModInformation.IsServer)
        {
            MessageBroker.Instance.Publish(__instance, CreateRemovedEvent(__instance, locationCharacter));
            return true;
        }

        if (LocationCharacterGuardPatches.IsLocalPlayerPartyCharacter(locationCharacter)) return true;
        if (locationCharacter.Character.IsHero)
        {
            Logger.Debug("Client removal of hero {Hero} from location {Location} blocked",
                locationCharacter.Character.StringId, __instance.StringId);
            return false;
        }

        if (!ContainerProvider.TryResolve<ILocationNpcRoster>(out var roster)) return true;
        var entryId = roster.GetEntryId(locationCharacter);
        if (entryId == null) return true;
        if (!ContainerProvider.TryResolve<ILocationNpcAuthorityState>(out var authority)) return true;

        var decision = DecideMissionRemoval(authority,
            isCurrentLocation: CampaignMission.Current?.Location == __instance,
            isPassageMove: authority.IsPassageMove(locationCharacter),
            containsEntry: __instance.ContainsCharacter(locationCharacter));
        switch (decision)
        {
            case MissionRemoval.RunOriginal:
                return true;
            case MissionRemoval.BlockNonHost:
                Logger.Debug("Client removal of NPC {Entry} from {Location} blocked because this client is not the host",
                    entryId, __instance.StringId);
                break;
            case MissionRemoval.AlreadyGone:
                // The list no longer holds the entry, so there is nothing to remove locally or to request.
                break;
            case MissionRemoval.Request:
                // The host waits for the server's exact-entry echo so a rejected request leaves its roster intact.
                MessageBroker.Instance.Publish(__instance, new LocationCharacterRemovalRequested(__instance, entryId));
                break;
        }

        return false;
    }

    /// <summary>What a client does with a synced NPC's removal: run vanilla's removal, block it, skip it, or ask the server.</summary>
    internal enum MissionRemoval { RunOriginal, BlockNonHost, AlreadyGone, Request }

    internal static MissionRemoval DecideMissionRemoval(ILocationNpcAuthorityState authority,
        bool isCurrentLocation, bool isPassageMove, bool containsEntry)
    {
        if (!isCurrentLocation || isPassageMove) return MissionRemoval.RunOriginal;
        var mission = authority.GetMissionAuthority();
        if (!mission.IsActive) return MissionRemoval.RunOriginal;
        if (!mission.IsLocalHost) return MissionRemoval.BlockNonHost;
        return containsEntry ? MissionRemoval.Request : MissionRemoval.AlreadyGone;
    }

    [HarmonyPatch(nameof(Location.RemoveAllCharacters), new Type[0])]
    [HarmonyPrefix]
    static bool RemoveAllCharactersPrefix(Location __instance)
    {
        if (CallOriginalPolicy.IsOriginalAllowed()) return true;

        // Clients clear locally (leaving a settlement clears temp characters); their synced
        // entries are rebuilt from the roster snapshot on the next settlement entry.
        if (ModInformation.IsClient) return true;

        var entryIds = Array.Empty<string>();
        if (ContainerProvider.TryResolve<ILocationNpcRoster>(out var roster))
            entryIds = __instance.GetCharacterList().Select(roster.GetEntryId).Where(id => id != null).ToArray();
        MessageBroker.Instance.Publish(__instance, new AllLocationCharactersRemoved(__instance, entryIds));

        return true;
    }

    // The predicate cannot be serialized (and the prison filter references Hero.MainHero, which
    // differs per machine), so the server snapshots the list and broadcasts the exact removals.
    [HarmonyPatch(nameof(Location.RemoveAllCharacters), typeof(Predicate<LocationCharacter>))]
    [HarmonyPrefix]
    static bool RemoveAllCharactersPredicatePrefix(Location __instance, ref List<LocationCharacter> __state)
    {
        if (CallOriginalPolicy.IsOriginalAllowed()) return true;
        if (ModInformation.IsClient) return true;

        __state = __instance.GetCharacterList()?.ToList();
        return true;
    }

    [HarmonyPatch(nameof(Location.RemoveAllCharacters), typeof(Predicate<LocationCharacter>))]
    [HarmonyPostfix]
    static void RemoveAllCharactersPredicatePostfix(Location __instance, List<LocationCharacter> __state)
    {
        PublishRemovedDiff(__instance, __state);
    }

    [HarmonyPatch(nameof(Location.RemoveAllHeroCharactersFromPrison))]
    [HarmonyPrefix]
    static bool RemoveAllHeroCharactersFromPrisonPrefix(Location __instance, ref List<LocationCharacter> __state)
    {
        if (CallOriginalPolicy.IsOriginalAllowed()) return true;
        if (ModInformation.IsClient) return true;

        __state = __instance.GetCharacterList()?.ToList();
        return true;
    }

    [HarmonyPatch(nameof(Location.RemoveAllHeroCharactersFromPrison))]
    [HarmonyPostfix]
    static void RemoveAllHeroCharactersFromPrisonPostfix(Location __instance, List<LocationCharacter> __state)
    {
        PublishRemovedDiff(__instance, __state);
    }

    private static void PublishRemovedDiff(Location location, List<LocationCharacter> before)
    {
        if (before == null) return;

        var remaining = new HashSet<LocationCharacter>(
            location.GetCharacterList() ?? Enumerable.Empty<LocationCharacter>());

        foreach (var removed in before.Where(entry => remaining.Contains(entry) == false))
        {
            if (removed?.Character == null) continue;

            MessageBroker.Instance.Publish(location, CreateRemovedEvent(location, removed));
        }
    }

    private static LocationCharacterRemoved CreateRemovedEvent(Location location, LocationCharacter entry)
    {
        string entryId = null;
        if (ContainerProvider.TryResolve<ILocationNpcRoster>(out var roster)) entryId = roster.GetEntryId(entry);

        return new LocationCharacterRemoved(location, entry.Character, entryId, agentAlreadyRemoved: false);
    }

    /// <summary>Adds an entry unless the location lists its id or is the local prison break's; call on the game thread in an
    /// AllowedThread scope. An ownerless location adds to the list directly, as vanilla AddCharacter dereferences the owner
    /// complex for heroes; an owned one uses ChangeLocation, which passes the arrival to a running mission there.</summary>
    internal static void AddEntry(ILocationNpcRoster roster, Location location, LocationCharacter locationCharacter, string entryId)
    {
        if (IsLocalPrisonBreakLocation(location)) return;
        // A puppet rebuild or roster snapshot may have added this entry before the server add arrived.
        var existing = roster.FindById(location, entryId);
        if (existing != null)
        {
            roster.Confirm(existing);
            return;
        }

        // Registered first because ChangeLocation can spawn the NPC on the location host, which reads
        // the entry id for its puppet record.
        roster.Register(locationCharacter, entryId);
        try
        {
            if (location._ownerComplex == null)
            {
                location._characterList ??= new List<LocationCharacter>();
                location._characterList.Add(locationCharacter);
            }
            else
            {
                location._ownerComplex.ChangeLocation(locationCharacter, null, location);
            }
        }
        catch (Exception exception)
        {
            Logger.Warning(exception, "[LocationNpc] Adding roster entry {EntryId} to {Location} threw",
                entryId, location.StringId);
            UndoFailedAdd(roster, location, locationCharacter);
            throw;
        }
    }

    // Unless the mission already spawned the NPC, unregister the entry so a replay or the next
    // snapshot retries the add. Vanilla ChangeLocation inserts it before the notify that can throw.
    private static void UndoFailedAdd(ILocationNpcRoster roster, Location location, LocationCharacter entry)
    {
        if (LocationCharacterGuardPatches.IsBoundToLiveAgent(entry)) return;

        // A hero's add already removed its old entry, so this one stays listed until the retried
        // add replaces it; other entries leave the list so the retry does not add a copy.
        if (!entry.Character.IsHero)
            location._characterList?.Remove(entry);
        roster.Unregister(entry);
    }

    /// <summary>Removes an entry unless the location is the local prison break's; call on the game thread in an
    /// AllowedThread scope. With notifyMission it uses vanilla's ChangeLocation where it can, which passes the exit to a
    /// running mission at that location; callers pass false when the host's agent is already gone.</summary>
    internal static void RemoveEntry(ILocationNpcRoster roster, Location location, LocationCharacter entry, bool notifyMission)
    {
        // Unregistered last, because the mission's fade inside ChangeLocation reads the entry id.
        try
        {
            if (IsLocalPrisonBreakLocation(location)) return;

            // ChangeLocation with a null target dereferences the location encounter whenever any mission runs, so
            // missions without one (field battles) use the plain removal.
            bool missionWithoutEncounter = CampaignMission.Current != null && PlayerEncounter.LocationEncounter == null;
            if (!notifyMission || location._ownerComplex == null || missionWithoutEncounter)
            {
                location.RemoveLocationCharacter(entry);
                return;
            }

            location._ownerComplex.ChangeLocation(entry, location, null);
        }
        finally
        {
            roster.Unregister(entry);
        }
    }

    /// <summary>Clears the list unless the location is the local prison break's; call on the game thread in an
    /// AllowedThread scope.</summary>
    internal static void RemoveAllLocationCharacters(Location location)
    {
        if (IsLocalPrisonBreakLocation(location)) return;

        location.RemoveAllCharacters();
    }

    // The prison break mission swaps in its own local prison roster, so server roster changes there would
    // spawn the real prisoners at the entrance. The roster is rebuilt when the player next enters the settlement.
    private static bool IsLocalPrisonBreakLocation(Location location) =>
        CampaignMission.Current?.Location == location &&
        Mission.Current?.GetMissionBehavior<PrisonBreakMissionController>() != null;
}
