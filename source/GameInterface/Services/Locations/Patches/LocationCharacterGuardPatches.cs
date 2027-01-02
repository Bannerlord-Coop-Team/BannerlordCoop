using Common;
using Common.Logging;
using GameInterface.Policies;
using HarmonyLib;
using SandBox.Missions.AgentBehaviors;
using SandBox.Missions.MissionLogics;
using SandBox.Objects;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.AgentOrigins;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.Locations.Patches;

/// <summary>
/// Client-side guards around the code paths that move characters between locations outside the
/// patched <see cref="Location"/> mutators.
/// </summary>
[HarmonyPatch]
internal class LocationCharacterGuardPatches
{
    private static readonly ILogger Logger = LogManager.GetLogger<LocationCharacterGuardPatches>();

    // On clients, settlement-NPC hero moves come from server broadcasts. The local player's own
    // accompanying companions are the exception: vanilla owns their location/AI lifecycle on this client.
    // Blocking other hero moves prevents ghost agents that have no authoritative roster entry.
    [HarmonyPatch(typeof(LocationComplex), nameof(LocationComplex.ChangeLocation))]
    [HarmonyPrefix]
    static bool ChangeLocationPrefix(LocationCharacter locationCharacter, Location fromLocation,
        Location toLocation, out IDisposable __state)
    {
        __state = null;
        if (CallOriginalPolicy.IsOriginalAllowed()) return true;
        if (ModInformation.IsServer) return true;
        if (fromLocation == null && ContainerProvider.TryResolve<ILocationMissionCharacters>(out var missionCharacters) &&
            missionCharacters.TryCapture(toLocation, locationCharacter)) return false;
        if (locationCharacter?.Character?.IsHero == true && !IsLocalPlayerPartyCharacter(locationCharacter)) return false;

        // Moving between two locations removes the NPC from the source without killing it.
        if (fromLocation != null && toLocation != null &&
            ContainerProvider.TryResolve<ILocationNpcAuthorityState>(out var authority))
        {
            __state = authority.BeginPassageMove(locationCharacter);
        }

        return true;
    }

    [HarmonyPatch(typeof(LocationComplex), nameof(LocationComplex.ChangeLocation))]
    [HarmonyFinalizer]
    static void ChangeLocationFinalizer(IDisposable __state) => __state?.Dispose();

    // Let vanilla spawn and drive this client's accompanying companions. Other clients never run this
    // local player's LocationEncounter; they receive the companions as controller-less P2P puppets.
    [HarmonyPatch(typeof(MissionLocationLogic), nameof(MissionLocationLogic.SpawnCharactersAccompanyingPlayer))]
    [HarmonyPrefix]
    static bool SpawnCharactersAccompanyingPlayerPrefix(bool noHorse)
    {
        bool shouldSpawn = CallOriginalPolicy.IsOriginalAllowed() ||
            ShouldSpawnAccompanyingCharacters(ModInformation.IsClient);

        if (ModInformation.IsClient)
            LogVanillaCompanionSpawnInput(noHorse, shouldSpawn);

        return shouldSpawn;
    }

    [HarmonyPatch(typeof(MissionLocationLogic), nameof(MissionLocationLogic.SpawnCharactersAccompanyingPlayer))]
    [HarmonyPostfix]
    static void SpawnCharactersAccompanyingPlayerPostfix()
    {
        if (ModInformation.IsClient)
            LogVanillaCompanionSpawnResult();
    }

    internal static bool ShouldSpawnAccompanyingCharacters(bool isClient) => isClient;

    private static void LogVanillaCompanionSpawnInput(bool noHorse, bool shouldSpawn)
    {
        try
        {
            LocationEncounter encounter = PlayerEncounter.LocationEncounter;
            Location currentLocation = CampaignMission.Current?.Location;
            var partyHeroDetails = new List<string>();
            var accompanyingDetails = new List<string>();

            MobileParty mainParty = MobileParty.MainParty;
            if (mainParty?.MemberRoster != null)
            {
                foreach (var element in mainParty.MemberRoster.GetTroopRoster())
                {
                    CharacterObject character = element.Character;
                    if (character?.IsHero != true || character == CharacterObject.PlayerCharacter) continue;

                    Hero hero = character.HeroObject;
                    partyHeroDetails.Add($"{character.StringId}(count={element.Number},wounded={hero?.IsWounded},prisoner={hero?.IsPrisoner},alive={hero?.IsAlive})");
                }
            }

            var accompanying = encounter?.CharactersAccompanyingPlayer;
            if (accompanying != null)
            {
                foreach (AccompanyingCharacter companion in accompanying)
                {
                    LocationCharacter entry = companion.LocationCharacter;
                    bool canEnter = currentLocation != null && companion.CanEnterLocation(currentLocation);
                    bool inRoster = currentLocation?.GetCharacterList()?.Contains(entry) == true;
                    accompanyingDetails.Add($"{entry?.Character?.StringId ?? "<null>"}(following={companion.IsFollowingPlayerAtMissionStart},canEnter={canEnter},inRoster={inRoster},wounded={entry?.Character?.HeroObject?.IsWounded})");
                }
            }

            Logger.Information(
                "[LocationCompanion] Vanilla accompanying spawn input: allowed={Allowed}, noHorse={NoHorse}, settlement={Settlement}, location={Location}, encounterEntries={EncounterCount} [{EncounterEntries}], mainPartyHeroes={PartyHeroCount} [{PartyHeroes}]",
                shouldSpawn,
                noHorse,
                encounter?.Settlement?.StringId ?? "<null>",
                currentLocation?.StringId ?? "<null>",
                accompanying?.Count ?? 0,
                string.Join(", ", accompanyingDetails),
                partyHeroDetails.Count,
                string.Join(", ", partyHeroDetails));

            if (shouldSpawn && partyHeroDetails.Count > 0 && (accompanying == null || accompanying.Count == 0))
            {
                Logger.Warning(
                    "[LocationCompanion] MainParty contains companion heroes but vanilla LocationEncounter has no accompanying entries. ClanMemberRolesCampaignBehavior did not add a bodyguard before mission open.");
            }
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "[LocationCompanion] Failed to inspect vanilla accompanying spawn input");
        }
    }

    private static void LogVanillaCompanionSpawnResult()
    {
        try
        {
            Mission mission = Mission.Current;
            Location currentLocation = CampaignMission.Current?.Location;
            LocationEncounter encounter = PlayerEncounter.LocationEncounter;
            var ownedAgentDetails = new List<string>();
            var missingCharacters = new List<string>();

            if (mission != null)
            {
                foreach (Agent agent in mission.Agents)
                {
                    if (ReferenceEquals(agent, Agent.Main)) continue;
                    if (!(agent.Origin is PartyAgentOrigin origin) || origin.Party != PartyBase.MainParty) continue;

                    ownedAgentDetails.Add($"{agent.Character?.StringId ?? "<null>"}(active={agent.IsActive()},health={agent.Health:0.##},controller={agent.Controller})");
                }
            }

            if (encounter?.CharactersAccompanyingPlayer != null && currentLocation != null)
            {
                foreach (AccompanyingCharacter companion in encounter.CharactersAccompanyingPlayer)
                {
                    LocationCharacter entry = companion.LocationCharacter;
                    bool woundedOutsideRoster = entry?.Character?.HeroObject?.IsWounded == true &&
                        currentLocation.GetCharacterList()?.Contains(entry) != true;
                    if (!companion.CanEnterLocation(currentLocation) || woundedOutsideRoster) continue;

                    bool found = false;
                    if (mission != null)
                    {
                        foreach (Agent agent in mission.Agents)
                        {
                            if (agent.Character == entry?.Character)
                            {
                                found = true;
                                break;
                            }
                        }
                    }

                    if (!found)
                        missingCharacters.Add(entry?.Character?.StringId ?? "<null>");
                }
            }

            Logger.Information(
                "[LocationCompanion] Vanilla accompanying spawn result: location={Location}, ownedCompanionAgents={AgentCount} [{Agents}]",
                currentLocation?.StringId ?? "<null>",
                ownedAgentDetails.Count,
                string.Join(", ", ownedAgentDetails));

            if (missingCharacters.Count > 0)
            {
                Logger.Warning(
                    "[LocationCompanion] Vanilla accompanying entries were eligible but produced no mission agent: [{Characters}]",
                    string.Join(", ", missingCharacters));
            }
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "[LocationCompanion] Failed to inspect vanilla accompanying spawn result");
        }
    }

    internal static bool IsLocalPlayerPartyCharacter(LocationCharacter locationCharacter)
    {
        return locationCharacter?.AgentOrigin is PartyAgentOrigin origin && origin.Party == PartyBase.MainParty;
    }

    // An entry is bound when a live mission agent carries its origin — the same reference-identity
    // rule native bookkeeping uses (MissionAgentHandler.IsAlreadySpawned).
    internal static bool IsBoundToLiveAgent(LocationCharacter locationCharacter)
    {
        var mission = Mission.Current;
        return mission != null && FindBoundAgent(mission, locationCharacter) != null;
    }

    internal static Agent FindBoundAgent(Mission mission, LocationCharacter entry)
    {
        foreach (var agent in mission.Agents)
        {
            if (agent.Origin == entry.AgentOrigin) return agent;
        }
        return null;
    }

    // On clients an ambient NPC's origin isn't always in the location's character list, so vanilla's
    // GetLocationCharacter returns null and the door-picking AI NREs on locationCharacter.FixedLocation.
    // Report the passage as unavailable so the agent just skips the door this tick.
    [HarmonyPatch(typeof(ChangeLocationBehavior), nameof(ChangeLocationBehavior.GetAvailability))]
    [HarmonyPrefix]
    static bool GetAvailabilityPrefix(ChangeLocationBehavior __instance, ref float __result)
    {
        if (CallOriginalPolicy.IsOriginalAllowed()) return true;
        if (ModInformation.IsServer) return true;

        if (CampaignMission.Current?.Location?.GetLocationCharacter(__instance.OwnerAgent.Origin) != null) return true;

        __result = 0f;
        return false;
    }

    // Same null location-character on the client reaches the passage AI, which hands it to
    // LocationComplex.CanIfMaleOrHero and NREs on locationCharacter.Character. Treat the passage as
    // disabled for that agent so it doesn't path through the door.
    [HarmonyPatch(typeof(PassageUsePoint), nameof(PassageUsePoint.IsDisabledForAgent))]
    [HarmonyPrefix]
    static bool IsDisabledForAgentPrefix(PassageUsePoint __instance, Agent agent, ref bool __result)
    {
        if (CallOriginalPolicy.IsOriginalAllowed()) return true;
        if (ModInformation.IsServer) return true;

        if (!agent.IsAIControlled || __instance.IsMissionExit || __instance.ToLocation == null) return true;
        if (CampaignMission.Current?.Location?.GetLocationCharacter(agent.Origin) != null) return true;

        __result = true;
        return false;
    }
}
