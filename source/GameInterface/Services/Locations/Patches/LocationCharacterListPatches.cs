using Common;
using Common.Logging;
using Common.Messaging;
using Common.Util;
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

/// <summary>
/// Patches for the methods mutating <see cref="Location"/>'s character list. The server broadcasts
/// every mutation; clients are blocked from mutating server-owned hero entries but retain vanilla
/// ownership of their own accompanying companions and non-hero ambience, because both lifecycles
/// only run on the machine whose player is visiting.
/// </summary>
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

        var decision = DecideMissionRemoval(authority, CampaignMission.Current?.Location == __instance,
            authority.IsPassageMove(locationCharacter), __instance.ContainsCharacter(locationCharacter));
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

    internal enum MissionRemoval { RunOriginal, BlockNonHost, AlreadyGone, Request }

    internal static MissionRemoval DecideMissionRemoval(ILocationNpcAuthorityState authority,
        bool isCurrentLocation, bool isPassageMove, bool containsEntry)
    {
        if (!isCurrentLocation || !authority.IsCoopLocationMissionActive || isPassageMove) return MissionRemoval.RunOriginal;
        if (!authority.IsLocalHostConfirmed) return MissionRemoval.BlockNonHost;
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

        MessageBroker.Instance.Publish(__instance, new AllLocationCharactersRemoved(__instance));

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

    // The entry id picks this NPC among others of its template; heroes and unsent NPCs have none.
    private static LocationCharacterRemoved CreateRemovedEvent(Location location, LocationCharacter entry)
    {
        string entryId = null;
        if (ContainerProvider.TryResolve<ILocationNpcRoster>(out var roster)) entryId = roster.GetEntryId(entry);

        return new LocationCharacterRemoved(location, entry.Character, entryId);
    }

    /// <summary>
    /// Adds an entry on the main thread under an allowed scope, unless the roster already holds its id.
    /// Vanilla AddCharacter dereferences the owner complex for hero entries, so an ownerless network-created
    /// location adds to the list directly; owned locations go through ChangeLocation, which also notifies
    /// a running mission at this location so the new arrival is spawned into the scene immediately.
    /// </summary>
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
            // Unless the mission already spawned the NPC, unregister the entry so a replay or the next
            // snapshot retries the add. Vanilla ChangeLocation inserts it before the notify that can throw.
            if (!LocationPuppetRosterBinder.IsBoundToLiveAgent(locationCharacter))
            {
                // A hero's add already removed its old entry, so this one stays listed until the retried
                // add replaces it; other entries leave the list so the retry does not add a copy.
                if (!locationCharacter.Character.IsHero)
                    location._characterList?.Remove(locationCharacter);
                roster.Unregister(locationCharacter);
            }
            throw;
        }
    }

    /// <summary>
    /// Removes an entry on the main thread under an allowed scope, notifying a running location
    /// mission when one is active. ChangeLocation with a null target dereferences the location
    /// encounter whenever any mission runs, so missions without one (field battles) fall back to
    /// the plain removal.
    /// </summary>
    internal static void RemoveEntry(ILocationNpcRoster roster, Location location, LocationCharacter entry, bool notifyMission = true)
    {
        bool hasEntryId = roster.GetEntryId(entry) != null;
        roster.Unregister(entry);

        if (IsLocalPrisonBreakLocation(location)) return;

        bool missionWithoutEncounter = CampaignMission.Current != null && PlayerEncounter.LocationEncounter == null;
        if (!notifyMission || location._ownerComplex == null || missionWithoutEncounter)
        {
            location.RemoveLocationCharacter(entry);
            return;
        }

        // The mission's fade runs inside ChangeLocation, after the roster stopped listing the entry.
        ExitingSyncedEntry = hasEntryId ? entry : null;
        try
        {
            location._ownerComplex.ChangeLocation(entry, location, null);
        }
        finally
        {
            ExitingSyncedEntry = null;
        }
    }

    // Game thread only: the server NPC whose removal is notifying the mission.
    internal static LocationCharacter ExitingSyncedEntry { get; private set; }

    public static void RemoveAllLocationCharacters(ILocationNpcRoster roster, Location location)
    {
        GameThread.Run(() =>
        {
            using (new AllowedThread())
            {
                foreach (var entry in location.GetCharacterList()?.ToList() ?? new List<LocationCharacter>())
                {
                    roster.Unregister(entry);
                }

                if (IsLocalPrisonBreakLocation(location)) return;

                location.RemoveAllCharacters();
            }
        });
    }

    // The prison break mission swaps in its own local prison roster, so server roster changes there would
    // spawn the real prisoners at the entrance. The roster is rebuilt when the player next enters the settlement.
    private static bool IsLocalPrisonBreakLocation(Location location) =>
        CampaignMission.Current?.Location == location &&
        Mission.Current?.GetMissionBehavior<PrisonBreakMissionController>() != null;
}
