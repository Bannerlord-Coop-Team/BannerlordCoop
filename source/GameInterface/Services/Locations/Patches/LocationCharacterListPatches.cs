using Common;
using Common.Logging;
using Common.Messaging;
using Common.Util;
using GameInterface.Policies;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.Locations.Messages;
using GameInterface.Services.ObjectManager;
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
/// The elected mission host requests removal of synced NPCs by entry id.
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

        SyncedLocationCharacters.AssignEntryId(locationCharacter);
        MessageBroker.Instance.Publish(__instance,
            LocationCharacterFactory.CreateAddedEvent(__instance, locationCharacter));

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
            MessageBroker.Instance.Publish(__instance, new LocationCharacterRemoved(__instance, locationCharacter.Character));
            return true;
        }

        if (LocationCharacterGuardPatches.IsLocalPlayerPartyCharacter(locationCharacter)) return true;
        if (locationCharacter.Character.IsHero)
        {
            Logger.Debug("Client removal of hero {Hero} from location {Location} blocked",
                locationCharacter.Character.StringId, __instance.StringId);
            return false;
        }

        var entryId = SyncedLocationCharacters.GetEntryId(locationCharacter);
        if (entryId == null || !ContainerProvider.TryResolve<ILocationNpcAuthorityState>(out var authority)) return true;

        var decision = DecideMissionRemoval(authority, CampaignMission.Current?.Location == __instance,
            authority.IsPassageMove(locationCharacter), __instance.ContainsCharacter(locationCharacter));
        if (decision == MissionRemoval.RunOriginal) return true;
        if (decision == MissionRemoval.BlockNonHost)
            Logger.Debug("Client removal of NPC {Entry} from {Location} blocked because this client is not the host",
                entryId, __instance.StringId);
        if (decision == MissionRemoval.Request)
            MessageBroker.Instance.Publish(__instance, new LocationCharacterRemovalRequested(__instance, entryId));

        // The host waits for the server's exact-entry echo so a rejected request leaves its roster intact.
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

            MessageBroker.Instance.Publish(location, new LocationCharacterRemoved(location, removed.Character));
        }
    }

    public static void AddLocationCharacter(Location location, LocationCharacter locationCharacter, string entryId)
    {
        GameThread.Run(() =>
        {
            using (new AllowedThread())
            {
                // A puppet rebuild or roster snapshot may have added this entry before the server add arrived.
                if (SyncedLocationCharacters.FindById(location, entryId) != null) return;
                AddEntry(location, locationCharacter, entryId);
            }
        });
    }

    /// <summary>
    /// Adds an entry on the main thread under an allowed scope. Vanilla AddCharacter dereferences
    /// the owner complex for hero entries, so an ownerless network-created location adds to the
    /// list directly; owned locations go through ChangeLocation, which also notifies a running
    /// mission at this location so the new arrival is spawned into the scene immediately.
    /// </summary>
    internal static void AddEntry(Location location, LocationCharacter locationCharacter, string entryId)
    {
        if (IsLocalPrisonBreakLocation(location)) return;

        if (location._ownerComplex == null)
        {
            location._characterList ??= new List<LocationCharacter>();
            location._characterList.Add(locationCharacter);
        }
        else
        {
            location._ownerComplex.ChangeLocation(locationCharacter, null, location);
        }

        // Registered after the add so a throwing mutator cannot leave a synced-but-absent entry.
        SyncedLocationCharacters.Register(locationCharacter, entryId);
    }

    public static void RemoveLocationCharacter(IObjectManager objectManager, NetworkRemoveLocationCharacter removal)
    {
        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObjectWithLogging(removal.LocationId, out Location location)) return;
            LocationCharacter entry;
            if (removal.EntryId != null)
            {
                entry = SyncedLocationCharacters.FindById(location, removal.EntryId);
            }
            else
            {
                if (!objectManager.TryGetObjectWithLogging(removal.CharacterId, out CharacterObject character)) return;
                entry = SyncedLocationCharacters.Find(location, character);
            }
            if (entry == null)
            {
                Logger.Debug("No roster entry for {Entry} in location {Location}",
                    removal.EntryId ?? removal.CharacterId, removal.LocationId);
                return;
            }

            using (new AllowedThread())
            {
                // The dead agent is already gone. Notifying the mission again can fade a survivor of the same template.
                RemoveEntry(location, entry, notifyMission: !removal.AgentAlreadyRemoved);
            }
        });
    }

    /// <summary>
    /// Removes an entry on the main thread under an allowed scope, notifying a running location
    /// mission when one is active. ChangeLocation with a null target dereferences the location
    /// encounter whenever any mission runs, so missions without one (field battles) fall back to
    /// the plain removal.
    /// </summary>
    internal static void RemoveEntry(Location location, LocationCharacter entry, bool notifyMission = true)
    {
        SyncedLocationCharacters.Unregister(entry);

        if (IsLocalPrisonBreakLocation(location)) return;

        bool missionWithoutEncounter = CampaignMission.Current != null && PlayerEncounter.LocationEncounter == null;
        if (!notifyMission || location._ownerComplex == null || missionWithoutEncounter)
        {
            location.RemoveLocationCharacter(entry);
            return;
        }

        location._ownerComplex.ChangeLocation(entry, location, null);
    }

    public static void RemoveAllLocationCharacters(Location location)
    {
        GameThread.Run(() =>
        {
            using (new AllowedThread())
            {
                foreach (var entry in location.GetCharacterList()?.ToList() ?? new List<LocationCharacter>())
                {
                    SyncedLocationCharacters.Unregister(entry);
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
