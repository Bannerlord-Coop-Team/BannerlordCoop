using Common;
using Common.Logging;
using Common.Messaging;
using GameInterface.Policies;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEvents.Patches;
using GameInterface.Services.MapEventSides.Messages;
using GameInterface.Services.MobileParties.Extensions;
using HarmonyLib;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace GameInterface.Services.MapEventSides.Patches;

[HarmonyPatch(typeof(MapEventSide))]
internal class MapEventSidePatches
{
    private static readonly ILogger Logger = LogManager.GetLogger<MapEventSidePatches>();

    private static readonly MethodInfo ListAddMethod =
        AccessTools.Method(
            typeof(List<MapEventParty>),
            nameof(List<MapEventParty>.Add),
            new[] { typeof(MapEventParty) });

    private static readonly MethodInfo AddInterceptMethod =
        AccessTools.Method(
            typeof(MapEventSidePatches),
            nameof(AddIntercept));

    // Keep the party report for a private mission, then skip vanilla's writes to the
    // server-managed CasualtyStrength and TroopCasualties.
    private static bool ReportOnly(MapEventSide side) =>
        ModInformation.IsClient && !CallOriginalPolicy.IsOriginalAllowed() && side.MapEvent.IsPrivateBattle();

    [HarmonyPatch(nameof(MapEventSide.OnTroopKilled))]
    [HarmonyPrefix]
    private static bool Prefix_OnTroopKilled(MapEventSide __instance, UniqueTroopDescriptor troopDesc1)
    {
        if (!ReportOnly(__instance)) return true;
        __instance._allocatedTroops[troopDesc1].OnTroopKilled(troopDesc1);
        return false;
    }

    [HarmonyPatch(nameof(MapEventSide.OnTroopWounded))]
    [HarmonyPrefix]
    private static bool Prefix_OnTroopWounded(MapEventSide __instance, UniqueTroopDescriptor troopDesc1)
    {
        if (!ReportOnly(__instance)) return true;
        __instance._allocatedTroops[troopDesc1].OnTroopWounded(troopDesc1);
        return false;
    }

    [HarmonyPatch(nameof(MapEventSide.OnTroopRouted))]
    [HarmonyPrefix]
    private static bool Prefix_OnTroopRouted(MapEventSide __instance, UniqueTroopDescriptor troopDesc1, bool isOrderRetreat)
    {
        if (!ReportOnly(__instance)) return true;
        if (!isOrderRetreat && (__instance.MapEvent.EventType != MapEvent.BattleTypes.Siege || __instance.MissionSide == BattleSideEnum.Attacker))
            __instance._allocatedTroops[troopDesc1].OnTroopRouted(troopDesc1);
        return false;
    }

    // Route player joins through the server so every client receives the same MapEventParty.
    [HarmonyPatch(nameof(MapEventSide.AddPartyInternal))]
    [HarmonyPrefix]
    private static bool Prefix_AddPartyInternal(MapEventSide __instance, PartyBase party)
    {
        // Server-approved replicated re-run: run the native add.
        if (CallOriginalPolicy.IsOriginalAllowed()) return true;

        if (ModInformation.IsServer)
        {
            if (ShouldBlockRaidAiIntervention(__instance, party))
                return false;

            // Walk-in joins set MapEventSide without asking CanPartyJoinBattle
            var mobileParty = party?.MobileParty;
            var closedToAi = mobileParty != null && !mobileParty.IsPlayerParty() &&
                mobileParty.AttachedTo?.MapEventSide != __instance && InteractionPatches.IsClosedToAiJoins(__instance.MapEvent);
            // A scripted battle is marked before Initialize adds its two leaders.
            var privateBattle = __instance.MapEvent.IsPrivateBattle() &&
                !(party == __instance.LeaderParty && InteractionPatches.IsInitializingBattle(__instance.MapEvent));
            if ((privateBattle || closedToAi) &&
                !(ContainerProvider.TryResolve<IScriptedPartyJoinScope>(out var joins) && joins.IsJoining(party)))
            {
                RaidAiInterventionSuppression.BlockJoin(__instance, party);
                return false;
            }

            return true;
        }

        // Client: route a player's join through the server. Non-player client-side adds keep their existing behavior.
        if (party?.MobileParty?.IsPlayerParty() == true && __instance.MapEvent != null)
        {
            var mapEvent = __instance.MapEvent;

            if (mapEvent.FindMapEventParty(party, out var existingSide) != null)
            {
                party._mapEventSide = existingSide;
                return false;
            }

            if (!TryGetCanonicalSide(mapEvent, __instance, out var side))
            {
                party._mapEventSide = null;
                Logger.Error("Player attempted to join a map event side that is not assigned to its map event");
                return false;
            }

            // The setter assigned this before calling AddPartyInternal. Clear it before publishing so a
            // synchronous authoritative echo cannot be erased after it attaches the real MapEventParty.
            party._mapEventSide = null;
            MessageBroker.Instance.Publish(__instance, new PlayerJoinBattleAttempted(party, mapEvent, side, PlayerEncounter.Current));
            return false;
        }

        return true;
    }

    private static bool TryGetCanonicalSide(MapEvent mapEvent, MapEventSide mapEventSide, out BattleSideEnum side)
    {
        if (ReferenceEquals(mapEvent.DefenderSide, mapEventSide))
        {
            side = BattleSideEnum.Defender;
            return true;
        }

        if (ReferenceEquals(mapEvent.AttackerSide, mapEventSide))
        {
            side = BattleSideEnum.Attacker;
            return true;
        }

        side = BattleSideEnum.None;
        return false;
    }

    private static bool ShouldBlockRaidAiIntervention(MapEventSide side, PartyBase party)
    {
        if (!RaidAiInterventionSuppression.ShouldSuppressParty(side, party))
            return false;

        RaidAiInterventionSuppression.BlockJoin(side, party);
        return true;
    }

    [HarmonyPatch(nameof(MapEventSide.AddPartyInternal))]
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> TranspilerBattlePartiesAdd(IEnumerable<CodeInstruction> instructions)
    {
        foreach (var instruction in instructions)
        {
            if (instruction.opcode == OpCodes.Callvirt &&
                instruction.Calls(ListAddMethod))
            {
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Call, AddInterceptMethod);
                continue;
            }

            yield return instruction;
        }
    }

    private static void AddIntercept(MBList<MapEventParty> battleParties, MapEventParty party, MapEventSide mapEventSide)
    {
        if (CallOriginalPolicy.IsOriginalAllowed())
        {
            battleParties.Add(party);
            return;
        }

        if (ModInformation.IsClient)
        {
            Logger.Error("Client attempted to add a managed battle party to a map event side");
            battleParties.Add(party);
            return;
        }

        battleParties.Add(party);

        var message = new MapEventPartyBattlePartyAdded(mapEventSide, party);

        MessageBroker.Instance.Publish(mapEventSide, message);
    }

    [HarmonyPatch(nameof(MapEventSide.HandleMapEventEndForPartyInternal))]
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var getMainParty = AccessTools.PropertyGetter(typeof(PartyBase), nameof(PartyBase.MainParty));
        var getMobileParty = AccessTools.PropertyGetter(typeof(PartyBase), nameof(PartyBase.MobileParty));

        var isPlayerParty = AccessTools.Method(
            typeof(MobilePartyExtensions),
            nameof(MobilePartyExtensions.IsPlayerParty),
            new[] { typeof(MobileParty) });

        if (getMainParty is null)
            throw new MissingMethodException("Failed to find PartyBase.MainParty getter");

        if (getMobileParty is null)
            throw new MissingMethodException("Failed to find PartyBase.MobileParty getter");

        if (isPlayerParty is null)
            throw new MissingMethodException("Failed to find MobilePartyExtensions.IsPlayerParty(MobileParty)");

        var toTroopRosterElementArray = typeof(Enumerable)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(method =>
                method.Name == nameof(Enumerable.ToArray) &&
                method.IsGenericMethodDefinition &&
                method.GetParameters().Length == 1)
            .MakeGenericMethod(typeof(TroopRosterElement));

        var materializedInstructions = new List<CodeInstruction>();
        var materializedDeathMarkedHeroes = false;
        foreach (var instruction in instructions)
        {
            materializedInstructions.Add(instruction);

            if (materializedDeathMarkedHeroes ||
                !(instruction.operand is MethodInfo method) ||
                method.Name != "WhereQ" ||
                !method.IsGenericMethod ||
                method.GetGenericArguments()[0] != typeof(TroopRosterElement)) continue;

            // Killing a companion can refresh this roster cache while vanilla is enumerating it
            materializedInstructions.Add(new CodeInstruction(OpCodes.Call, toTroopRosterElementArray));
            materializedDeathMarkedHeroes = true;
        }

        if (!materializedDeathMarkedHeroes)
        {
            throw new Exception(
                "Failed to patch MapEventSide.HandleMapEventEndForPartyInternal: " +
                "could not find the death-marked hero query.");
        }

        var matcher = new Queue<CodeInstruction>();
        var patched = false;

        foreach (var instruction in materializedInstructions)
        {
            matcher.Enqueue(instruction);

            if (matcher.Count > 3)
            {
                yield return matcher.Dequeue();
            }

            if (patched || matcher.Count != 3)
                continue;

            var window = matcher.ToArray();

            /*
             * Looking for:
             *
             * ldarg.1
             * call PartyBase::get_MainParty
             * beq IL_0160
             *
             * Then inserting:
             *
             * ldarg.1
             * callvirt PartyBase::get_MobileParty
             * call MobilePartyExtensions::IsPlayerParty
             * brtrue IL_0160
             */
            if (window[0].opcode != OpCodes.Ldarg_1)
                continue;

            if (!window[1].Calls(getMainParty))
                continue;

            if (window[2].opcode != OpCodes.Beq &&
                window[2].opcode != OpCodes.Beq_S)
                continue;

            var skipDestroyLabel = (Label)window[2].operand;

            while (matcher.Count > 0)
            {
                yield return matcher.Dequeue();
            }

            yield return new CodeInstruction(OpCodes.Ldarg_1);
            yield return new CodeInstruction(OpCodes.Callvirt, getMobileParty);
            yield return new CodeInstruction(OpCodes.Call, isPlayerParty);
            yield return new CodeInstruction(OpCodes.Brtrue, skipDestroyLabel);

            patched = true;
        }

        while (matcher.Count > 0)
        {
            yield return matcher.Dequeue();
        }

        if (!patched)
        {
            throw new Exception(
                "Failed to patch MapEventSide.HandleMapEventEndForPartyInternal: " +
                "could not find PartyBase.MainParty equality check.");
        }
    }
}
