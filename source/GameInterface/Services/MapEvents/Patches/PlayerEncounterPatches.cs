using Autofac;
using Common;
using Common.Logging;
using Common.Messaging;
using GameInterface.Policies;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Initialization;
using GameInterface.Services.MapEvents.Interfaces;
using GameInterface.Services.MapEvents.Messages.Conversation;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MobileParties.Messages.Behavior;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.PlayerCaptivityService.Messages;
using HarmonyLib;
using Helpers;
using SandBox.View.Map;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Naval;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Siege;

namespace GameInterface.Services.MapEvents.Patches;

[HarmonyPatch(typeof(PlayerEncounter))]
internal class PlayerEncounterPatches
{
    private static readonly ILogger Logger = LogManager.GetLogger<PlayerEncounterPatches>();
    private static readonly object rejectedEncounterRecoveryLock = new object();
    private static readonly HashSet<PlayerEncounter> pendingRejectedEncounterRecoveries =
        new HashSet<PlayerEncounter>();

    [HarmonyPatch(nameof(PlayerEncounter.JoinBattleInternal))]
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> JoinBattleCampTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        var setter = AccessTools.PropertySetter(typeof(MobileParty), nameof(MobileParty.BesiegerCamp));
        var apply = AccessTools.Method(typeof(PlayerEncounterPatches), nameof(ApplyJoinBattleCamp));
        bool replaced = false;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(setter) || instruction.Calls(apply))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = apply;
                replaced = true;
            }
            yield return instruction;
        }

        if (!replaced)
            throw new InvalidOperationException("Could not find the siege camp assignment in PlayerEncounter.JoinBattleInternal");
    }

    private static void ApplyJoinBattleCamp(MobileParty party, BesiegerCamp camp)
    {
        // A pending client join has no camp until the server accepts and replicates it.
        if (ModInformation.IsServer || CallOriginalPolicy.IsOriginalAllowed())
            party.BesiegerCamp = camp;
    }

    [HarmonyPatch(nameof(PlayerEncounter.RestartPlayerEncounter))]
    [HarmonyPrefix]
    public static bool RestartPlayerEncounterPrefix(PartyBase defenderParty, PartyBase attackerParty, bool forcePlayerOutFromSettlement)
    {
        // Our own server-approved re-run (AllowedThread) runs the real RestartPlayerEncounter.
        if (CallOriginalPolicy.IsOriginalAllowed()) return true;

        if (EncounterManagerPatches.IsPendingParty(attackerParty) ||
            EncounterManagerPatches.IsPendingParty(defenderParty))
            return false;

        // The server runs RestartPlayerEncounter locally (authoritative).
        if (ModInformation.IsServer) return true;

        // Client: gate the encounter restart behind server approval. The send is rate-limited in
        // ConversationRequestHandler (max 1 request / 500ms) so a retried restart does not spam the server. On
        // approval the handler re-runs RestartPlayerEncounter under an AllowedThread; rejected requests never re-run it.
        MessageBroker.Instance.Publish(null, new ConversationRequested(defenderParty, attackerParty, forcePlayerOutFromSettlement, ConversationRestartSource.PlayerEncounter, false));

        return false;
    }

    [HarmonyPatch("StartBattleInternal")]
    [HarmonyPrefix]
    public static bool StartBattleInternalPrefix(PlayerEncounter __instance, ref MapEvent __result)
    {
        // The server is authoritative and creates the MapEvent locally.
        if (ModInformation.IsServer) return true;

        // The previous round's result is cleared here, not in ContinueBattle.
        __instance._campaignBattleResult = null;

        // Approved restarts run under AllowedThread, but clients must still adopt the same server-authoritative
        // MapEvent and id instead of creating an unregistered local copy.

        // If a MapEvent is already attached (e.g. the player joined an existing battle), keep vanilla behavior.
        if (__instance._mapEvent != null)
        {
            __result = __instance._mapEvent;
            return false;
        }

        // The encounter menus can retry StartBattle before deferred rejected-encounter recovery runs.
        if (IsRejectedEncounterRecoveryPending(__instance))
        {
            __result = null;
            return false;
        }

        RetargetFriendlySiegeToCamp(__instance);

        if (!ContainerProvider.TryResolve<MapEventCreationCoordinator>(out var coordinator))
        {
            Logger.Error("Unable to resolve {Coordinator}; aborting client battle start", nameof(MapEventCreationCoordinator));
            __result = null;
            return false;
        }

        var flags = new BattleCreationFlags(
            forceRaid: __instance.ForceRaid,
            forceSallyOut: __instance.ForceSallyOut,
            forceVolunteers: __instance.ForceVolunteers,
            forceSupplies: __instance.ForceSupplies,
            isSallyOutAmbush: __instance._isSallyOutAmbush,
            forceBlockadeAttack: __instance.ForceBlockadeAttack,
            forceBlockadeSallyOutAttack: __instance.ForceBlockadeSallyOutAttack,
            forceHideoutSendTroops: __instance.ForceHideoutSendTroops);

        var creationResult = coordinator.RequestBlocking(__instance._attackerParty, __instance._defenderParty, flags);
        var mapEvent = creationResult.MapEvent;

        if (mapEvent == null)
        {
            if (creationResult.Outcome == MapEventCreationOutcome.Rejected)
            {
                Logger.Warning("Server rejected client battle start; returning the pending encounter to the map");
                QueueRejectedEncounterRecovery(__instance);
            }
            else
            {
                // The server may still have created the event. Keep the encounter until later sync reconciles it.
                Logger.Error("Aborting client battle start: authoritative map event creation was not resolved");
            }

            __result = null;
            return false;
        }

        __instance._mapEvent = mapEvent;
        __result = mapEvent;
        return false;
    }

    // Mirrors the camp restart in game_menu_join_encounter_help_defenders_on_consequence, which waits for server
    // approval on a client, so any client StartBattle against a friendly besieged settlement targets its camp.
    private static void RetargetFriendlySiegeToCamp(PlayerEncounter encounter)
    {
        var settlement = encounter._defenderParty?.Settlement;
        var campLeader = settlement?.SiegeEvent?.BesiegerCamp?.LeaderParty;
        if (campLeader == null || campLeader.MapEvent != null) return;

        var attackerFaction = encounter._attackerParty?.MapFaction;
        if (attackerFaction == null || attackerFaction.IsAtWarWith(settlement.MapFaction)) return;

        encounter.SetupFields(encounter._attackerParty, campLeader.Party);
    }

    private static void QueueRejectedEncounterRecovery(PlayerEncounter rejectedEncounter)
    {
        lock (rejectedEncounterRecoveryLock)
        {
            if (!pendingRejectedEncounterRecoveries.Add(rejectedEncounter))
                return;
        }

        GameThread.EnqueueSafe(
            () =>
            {
                try
                {
                    RecoverEncounterWithoutMapEvent(rejectedEncounter);
                }
                finally
                {
                    lock (rejectedEncounterRecoveryLock)
                    {
                        pendingRejectedEncounterRecoveries.Remove(rejectedEncounter);
                    }
                }
            },
            nameof(QueueRejectedEncounterRecovery));
    }

    private static bool IsRejectedEncounterRecoveryPending(PlayerEncounter encounter)
    {
        lock (rejectedEncounterRecoveryLock)
        {
            return pendingRejectedEncounterRecoveries.Contains(encounter);
        }
    }

    private static bool RecoverEncounterWithoutMapEvent(
        PlayerEncounter encounter,
        bool forcePlayerOutFromSettlement = true)
    {
        if (encounter == null || !ReferenceEquals(PlayerEncounter.Current, encounter))
            return false;

        if (encounter._mapEvent != null || MobileParty.MainParty?.MapEvent != null)
            return false;

        PlayerEncounter.LeaveEncounter = true;
        PlayerEncounter.Finish(forcePlayerOutFromSettlement);
        return true;
    }

    // Vanilla dereferences Battle ?? EncounteredBattle before its own null check. A rejected creation leaves
    // both absent, so let Leave perform the same recovery as the deferred rejection path.
    [HarmonyPatch(typeof(MenuHelper), nameof(MenuHelper.EncounterLeaveConsequence))]
    [HarmonyPrefix]
    private static bool EncounterLeaveWithoutMapEventPrefix()
    {
        if (CallOriginalPolicy.IsOriginalAllowed()) return true;
        if (ModInformation.IsServer) return true;

        var encounter = PlayerEncounter.Current;
        if (encounter == null)
        {
            if (MobileParty.MainParty?.BesiegerCamp != null)
                return true;

            GameMenu.ExitToLast();
            return false;
        }

        if (encounter._mapEvent != null || encounter.GetEncounteredBattleOrNull() != null)
            return true;

        var mainParty = MobileParty.MainParty;
        if (mainParty.BesiegerCamp != null)
        {
            if (mainParty.BesiegerCamp.SiegeEvent != null)
                return true;

            mainParty._besiegerCamp = null;
        }

        // Same as vanilla, leave a village but stay in a fortification, then restart the settlement encounter
        var currentSettlement = mainParty.CurrentSettlement;
        bool isInVillage = currentSettlement != null && !currentSettlement.IsFortification;
        bool recovered = RecoverEncounterWithoutMapEvent(encounter, forcePlayerOutFromSettlement: isInVillage);
        if (recovered && currentSettlement != null)
        {
            EncounterManager.StartSettlementEncounter(mainParty, currentSettlement);
        }
        return false;
    }

    [HarmonyPatch("PlayerSurrenderInternal")]
    [HarmonyPrefix]
    public static bool PlayerSurrenderInternalPrefix(ref PlayerEncounter __instance)
    {
        if (CallOriginalPolicy.IsOriginalAllowed()) return true;

        if (ModInformation.IsServer) return true;

        // Preserve vanilla's local pending state so a delayed server response cannot enqueue duplicate surrender requests.
        if (__instance._playerSurrender) return false;

        Logger.Information(
            "[PvPBattleEncounterTrace] Battle encounter option clicked: surrender; party={PartyId} mapEvent={MapEventId} menu={Menu} encounter={Encounter}",
            DescribePartyForTrace(MobileParty.MainParty?.Party),
            DescribeMapEventForTrace(GetCurrentMapEventForTrace()),
            Campaign.Current?.CurrentMenuContext?.GameMenu?.StringId ?? "<none>",
            PlayerEncounter.Current != null);

        // Latching before the request can be sent would leave Surrender dead for the rest of the encounter.
        if (!IsSurrenderRequestReady(__instance))
        {
            Logger.Warning("Surrender clicked before the server's map event reached this client; request not sent");
            return false;
        }

        __instance._playerSurrender = true;

        var message = new PlayerSurrendered(GetSurrenderMapEvent(__instance), MobileParty.MainParty);

        MessageBroker.Instance.Publish(__instance, message);

        return false;
    }

    /// <summary>
    /// The map event a surrender asks the server to resolve: the encounter's own, or the main party's when the
    /// encounter has not adopted it yet (vanilla's UpdateInternal and InitAux adopt MapEvent.PlayerMapEvent the
    /// same way; <see cref="EncounterMenuConditionRefresher"/> reruns that init when the event lands late).
    /// </summary>
    internal static MapEvent GetSurrenderMapEvent(PlayerEncounter encounter)
        => encounter?._mapEvent ?? MapEvent.PlayerMapEvent;

    /// <summary>
    /// The surrender request names <see cref="GetSurrenderMapEvent"/>, so it can only be sent once that event has
    /// reached this client and finished initializing.
    /// </summary>
    internal static bool IsSurrenderRequestReady(PlayerEncounter encounter)
    {
        var mapEvent = GetSurrenderMapEvent(encounter);
        if (mapEvent == null) return false;

        if (ContainerProvider.TryResolve<IMapEventInitializationBarrier>(out var barrier) && barrier.IsPending(mapEvent))
            return false;

        return ContainerProvider.TryResolve<IObjectManager>(out var objectManager) &&
               objectManager.TryGetId(mapEvent, out _);
    }

    // Vanilla looks up MainParty's MapEventParty via PartiesOnSide(PlayerSide), which indexes _sides by
    // (int)PlayerSide and throws once a teardown nulls MainParty's MapEventSide (PlayerSide becomes
    // BattleSideEnum.None). Search both sides for MainParty directly, and read its loot rate off the side it's
    // on — never via PlayerSide. If teardown already removed it from both, fall back to the OnClientDestroyed snapshot.
    [HarmonyPatch(nameof(PlayerEncounter.GetBattleRewards))]
    [HarmonyPrefix]
    private static bool GetBattleRewardsPrefix(PlayerEncounter __instance, out ExplainedNumber renownChange,
        out ExplainedNumber influenceChange, out ExplainedNumber moraleChange, out float playerEarnedLootRate,
        out Figurehead playerEarnedFigurehead)
    {
        var mapEvent = __instance._mapEvent;
        playerEarnedFigurehead = __instance.PlayerLootedFigurehead;

        var mapEventParty = mapEvent.FindMapEventParty(PartyBase.MainParty, out var mainPartySide);

        if (mapEventParty != null)
        {
            renownChange = mapEventParty.GainedRenownExplained;
            influenceChange = mapEventParty.GainedInfluenceExplained;
            moraleChange = mapEventParty.GainedMoraleExplained;
            playerEarnedLootRate = mainPartySide.GetPartyContributionRate(mapEventParty);
            return false;
        }

        if (ContainerProvider.TryResolve<IMainPartyBattleRewardsCache>(out var cache)
            && cache.TryGet(mapEvent, out renownChange, out influenceChange, out moraleChange, out playerEarnedLootRate))
        {
            return false;
        }

        renownChange = default;
        influenceChange = default;
        moraleChange = default;
        playerEarnedLootRate = 0f;
        Logger.Warning("GetBattleRewards: MainParty not found on either side of {MapEvent} and no cached snapshot; defaulting rewards to zero", mapEvent);
        return false;
    }

    [HarmonyPatch(nameof(PlayerEncounter.Finish))]
    [HarmonyPrefix]
    private static bool FinishPrefix(out string __state)
    {
        // Finish clears the battle, so the postfix's notice reads which one ended from here.
        __state = PlayerEncounter.Battle?.StringId;

        if (ModInformation.IsServer || CallOriginalPolicy.IsOriginalAllowedForOwnershipGate())
            return true;

        if (TryCancelPendingVillageJoin()) return true;

        // Receive callbacks must not finalize a live raid owned by this encounter.
        var mapEvent = PlayerEncounter.Battle;
        if (!mapEvent.IsRaidHostileAction() || mapEvent.IsFinalized)
            return true;

        if (CallOriginalPolicy.IsOriginalAllowed())
            Logger.Debug("Ignored received raid encounter finish for {MapEventId}. {StackTrace}",
                mapEvent.StringId, System.Environment.StackTrace);
        else
            MessageBroker.Instance.Publish(mapEvent, new MapEventFinalizeAttempted(mapEvent));

        return false;
    }

    /// <summary>Cancels a waiting village join, sends its leave immediately, and clears the encounter battle so vanilla Finish exits without finalizing a battle the party never joined.</summary>
    private static bool TryCancelPendingVillageJoin()
    {
        var mapEvent = PlayerEncounter.Battle;
        if (!mapEvent.IsVillageHostileAction()) return false;
        if (!ContainerProvider.TryResolve<IBattleJoinRequestTracker>(out var joinRequests)) return false;

        var wasCancelled = joinRequests.IsCancelled(PartyBase.MainParty, mapEvent);
        string mapEventId = null;
        string requestId = null;
        if (!wasCancelled && !joinRequests.TryCancel(PartyBase.MainParty, mapEvent, out mapEventId, out requestId)) return false;

        if (!wasCancelled)
        {
            Logger.Debug("Cancelled the waiting village join of PartyId={PartyId} on leave", DescribePartyForTrace(PartyBase.MainParty));
            MessageBroker.Instance.Publish(
                mapEvent,
                new PlayerLeaveBattleAttempted(
                    PartyBase.MainParty,
                    finishLocalMenus: false,
                    expectedMapEventId: mapEventId,
                    cancelRequestId: requestId));
        }

        PlayerEncounter.Current._mapEvent = null;
        return true;
    }

    // When an open-map encounter finishes on a client (e.g. you close a conversation with a lord party), the
    // player party is usually still engaging that party. PlayerEncounter.Current then becomes null, so on the next
    // tick EncounterManager.HandleEncounterForMobileParty re-fires RestartPlayerEncounter, which we gate and the
    // server re-approves — reopening the conversation in a loop. Native's encounter-leave consequences all
    // SetMoveModeHold to disengage; do the same here so the party stops engaging and the loop ends.
    [HarmonyPatch(nameof(PlayerEncounter.Finish))]
    [HarmonyPostfix]
    private static void FinishPostfix(bool __runOriginal, string __state)
    {
        if (!__runOriginal || ModInformation.IsServer) return;

        // The server holds the AI party this player was conversing with; tell it the encounter is over.
        MessageBroker.Instance.Publish(null, new ConversationEnded(__state));

        // Skip our own server-approved restart: RestartPlayerEncounter calls Finish internally, and we run that
        // under an AllowedThread. Holding there would fight the restart we just asked the server to authorize.
        if (CallOriginalPolicy.IsOriginalAllowed()) return;

        var mainParty = MobileParty.MainParty;

        // Don't interfere with battle flow.
        if (mainParty.MapEvent != null) return;

        // Stops the party locally, but no further: dynamic sync is server-authoritative (a client-side write
        // is applied locally and dropped, never sent), so this hold cannot clear the engage order the server
        // still has from when the player targeted the AI party (DefaultBehavior = EngageParty). Left alone,
        // the owning client gets pulled back into following that party after the dialog closes while the
        // server and the other clients show it stationary (issue #1311).
        mainParty.SetMoveModeHold();

        // So also publish the hold through the gated AI-behavior channel — the one client-initiated path the
        // server applies and re-broadcasts (with its position snapshot) to every client, including this one.
        // That makes the hold authoritative everywhere and clears the stale engage order at its source.
        MessageBroker.Instance.Publish(mainParty.Ai, new PartyBehaviorChangeAttempted(mainParty));
    }

    // Native blocks defender-side parties from leaving; allow a joiner (a non-leader of its side) to leave,
    // since it is neither the aggressor nor the attacked target.
    [HarmonyPatch(typeof(EncounterGameMenuBehavior), "game_menu_encounter_leave_on_condition")]
    [HarmonyPostfix]
    private static void EncounterLeaveConditionPostfix(MenuCallbackArgs args, ref bool __result)
    {
        if (__result) return;
        if (!IsBattleJoiner()) return;

        args.optionLeaveType = GameMenuOption.LeaveType.Leave;
        __result = true;
    }

    // Open-field "encounter" Leave runs local-only on the client (teleport out, local auto-sim, side leave), so the
    // server keeps the party engaged and pulls it back. A side leader leaving ends the event: route the authoritative
    // finalize round-trip. A joiner only removes itself (battle continues): replicate the removal, then let native do
    // the local teardown. Both clear the engage order. Settlements/sieges keep their own synced flows.
    [HarmonyPatch(typeof(EncounterGameMenuBehavior), "game_menu_encounter_leave_on_consequence")]
    [HarmonyPrefix]
    private static bool EncounterLeavePrefix()
    {
        if (CallOriginalPolicy.IsOriginalAllowed()) return true;

        var mainParty = MobileParty.MainParty;
        if (mainParty.CurrentSettlement != null || mainParty.BesiegedSettlement != null)
            return true;

        var mapEvent = mainParty.MapEvent;
        if (mapEvent == null) return true;

        var isBattleJoiner = IsBattleJoiner();
        Logger.Information(
            "[PvPBattleEncounterTrace] Battle encounter option clicked: leave; party={PartyId} mapEvent={MapEventId} isBattleJoiner={IsBattleJoiner} menu={Menu} encounter={Encounter}",
            DescribePartyForTrace(mainParty.Party),
            DescribeMapEventForTrace(mapEvent),
            isBattleJoiner,
            Campaign.Current?.CurrentMenuContext?.GameMenu?.StringId ?? "<none>",
            PlayerEncounter.Current != null);

        if (isBattleJoiner)
        {
            // Block native: its LeaveBattle finalizes the whole event when the side has no NPC parties (an
            // all-player PvP side). Remove only this party authoritatively; the UI tears down on removal.
            MessageBroker.Instance.Publish(mainParty, new PlayerLeaveBattleAttempted(mainParty.Party));
            ClearEngageOrder(mainParty);
            return false;
        }

        // Side leader: route every instance, including the host, through the synced finalize path so the
        // local encounter menu is explicitly closed after server-authoritative teardown.
        MessageBroker.Instance.Publish(mapEvent, new MapEventFinalizeAttempted(mapEvent));
        ClearEngageOrder(mainParty);
        CloseLocalEncounterMenu(mainParty);
        return false;
    }

    private static void CloseLocalEncounterMenu(MobileParty mainParty)
    {
        if (mainParty?.MapEvent != null)
            mainParty.Party._mapEventSide = null;

        if (PlayerEncounter.Current != null)
        {
            PlayerEncounter.LeaveEncounter = true;
            try
            {
                PlayerEncounter.Finish(true);
            }
            finally
            {
                Campaign.Current.PlayerEncounter = null;
            }
        }

        if (Campaign.Current?.CurrentMenuContext != null)
            GameMenu.ExitToLast();
    }

    private static bool IsBattleJoiner()
    {
        var side = MobileParty.MainParty?.Party?.MapEventSide;
        return side != null && side.LeaderParty != MobileParty.MainParty.Party;
    }

    private static MapEvent GetCurrentMapEventForTrace()
    {
        return PlayerEncounter.Current?._mapEvent ?? MobileParty.MainParty?.MapEvent;
    }

    private static string DescribePartyForTrace(PartyBase party)
    {
        if (party == null)
            return "<null>";

        if (ContainerProvider.TryResolve<IObjectManager>(out var objectManager) && objectManager.TryGetId(party, out var partyId))
            return partyId;

        return party.MobileParty?.StringId ?? party.Name?.ToString() ?? "<unregistered-party>";
    }

    private static string DescribeMapEventForTrace(MapEvent mapEvent)
    {
        if (mapEvent == null)
            return "<null>";

        if (ContainerProvider.TryResolve<IObjectManager>(out var objectManager) && objectManager.TryGetId(mapEvent, out var mapEventId))
            return mapEventId;

        return mapEvent.StringId ?? "<unregistered-map-event>";
    }

    private static void ClearEngageOrder(MobileParty party)
    {
        party.SetMoveModeHold();
        MessageBroker.Instance.Publish(party.Ai, new PartyBehaviorChangeAttempted(party));
    }

    // After a victory vanilla thanks every side leader the player helped in a conversation; another player's hero is no
    // lord to thank, and that conversation mission held the encounter open past the server's close.
    [HarmonyPatch(nameof(PlayerEncounter.DoPlayerVictory))]
    [HarmonyPostfix]
    internal static void SkipHelpedPlayerHeroes(PlayerEncounter __instance)
    {
        __instance._helpedHeroes?.RemoveAll(hero => hero.IsPlayerHero());
    }

    // A member back on the map before the server concluded waits for the server's loot, which advances this encounter;
    // native would generate it again locally.
    [HarmonyPatch(nameof(PlayerEncounter.DoApplyMapEventResults))]
    [HarmonyPrefix]
    private static bool WaitForServerResults(PlayerEncounter __instance)
    {
        if (ModInformation.IsServer) return true;
        var mapEvent = __instance._mapEvent;
        if (mapEvent == null) return true;
        if (!mapEvent.WaitsForServerResults()) return true;

        __instance._stateHandled = true;
        return false;
    }

    [HarmonyPatch(nameof(PlayerEncounter.Update))]
    [HarmonyPrefix]
    public static bool UpdatePrefix()
    {
        if (ContainerProvider.TryResolve<IMapEventInitializationBarrier>(out var initializationBarrier))
            initializationBarrier.CompleteDeferredEncounterCleanup();

        var playerEncounter = PlayerEncounter.Current;
        if (playerEncounter == null) return false;
        var mapEvent = MapEvent.PlayerMapEvent;
        if (mapEvent != null &&
            (!mapEvent.IsRaid ||
             !MapEventInitializationBarrier.IsBattleResultEncounter(playerEncounter)))
            return true;

        var activeState = TaleWorlds.Core.Game.Current?.GameStateManager?.ActiveState;
        if (activeState is PartyState or InventoryState)
            return false;
        if (ShouldDeferAfterBattle(
                activeState,
                TaleWorlds.ScreenSystem.ScreenManager.TopScreen == MapScreen.Instance))
            return false;
        if (PlayerCaptivity.IsCaptive) return false;

        if (ContainerProvider.TryGetContainer(out var container) == false) return true;

        var playerEncounterInterface = container.Resolve<IPlayerEncounterInterface>();
        playerEncounterInterface.UpdateInternalAfterBattle(playerEncounter);

        return false;
    }

    internal static bool ShouldDeferAfterBattle(TaleWorlds.Core.GameState activeState, bool isMapScreenTop)
    {
        // Wait for the previous loot screen to finish leaving before opening the next one.
        return activeState is PartyState or InventoryState || !isMapScreenTop;
    }
}

/// <summary>
/// StartBattleInternal calls <see cref="MapEventComponent.AddNearbyPartiesToPlayerMapEvent"/>, which
/// each component type overrides. Co-op keeps skipping the local nearby-party pull, so every override is patched.
/// </summary>
[HarmonyPatch]
internal class SkipAddNearbyPartiesToPlayerMapEventPatch
{
    private static IEnumerable<MethodBase> TargetMethods() =>
        typeof(MapEventComponent).Assembly.GetTypes()
            .Where(type => !type.IsAbstract && type.IsSubclassOf(typeof(MapEventComponent)))
            .Select(type => AccessTools.DeclaredMethod(type, nameof(MapEventComponent.AddNearbyPartiesToPlayerMapEvent)))
            .Where(method => method != null);

    [HarmonyPrefix]
    private static bool Prefix() => false;
}
