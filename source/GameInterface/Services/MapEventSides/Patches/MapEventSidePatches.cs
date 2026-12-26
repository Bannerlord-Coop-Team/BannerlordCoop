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

    // Route player joins through the server so every client receives the same MapEventParty.
    [HarmonyPatch(nameof(MapEventSide.AddPartyInternal))]
    [HarmonyPrefix]
    private static bool Prefix_AddPartyInternal(MapEventSide __instance, PartyBase party)
    {
        // Checked before the allowed-thread return, so a server add made under it, such as an army merge, is refused too.
        if (ModInformation.IsServer &&
            party?.MobileParty != null &&
            ContainerProvider.TryResolve<IPracticeBattleService>(out var practiceBattleService) &&
            !practiceBattleService.MayBeAdded(__instance.MapEvent, party))
        {
            Logger.Warning("Refusing party {Party}: it may not join this practice battle", party.MobileParty.StringId);
            RefuseJoin(__instance, party);
            return false;
        }

        // Server-approved replicated re-run: run the native add.
        if (CallOriginalPolicy.IsOriginalAllowed()) return TryRememberPracticeHealth(__instance, party);

        if (ModInformation.IsServer)
        {
            if (ShouldBlockRaidAiIntervention(__instance, party))
                return false;

            // Walk-in joins set MapEventSide without asking CanPartyJoinBattle
            var mobileParty = party?.MobileParty;
            if (mobileParty != null && !mobileParty.IsPlayerParty() && mobileParty.AttachedTo?.MapEventSide != __instance &&
                InteractionPatches.IsClosedToAiJoins(__instance.MapEvent))
            {
                RaidAiInterventionSuppression.BlockJoin(__instance, party);
                return false;
            }

            return TryRememberPracticeHealth(__instance, party);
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

    // False when a party that came along with its army leader must stay out, because its health could not be recorded.
    private static bool TryRememberPracticeHealth(MapEventSide side, PartyBase party)
    {
        if (!ModInformation.IsServer || !PracticeBattles.IsPractice(side.MapEvent) ||
            !ContainerProvider.TryResolve<IPracticeBattleHealth>(out var health))
            return true;

        try
        {
            health.Remember(party);
            return true;
        }
        catch (Exception e)
        {
            Logger.Error(e, "Keeping party {Party} out of a practice battle: its health could not be recorded", party.MobileParty.StringId);
            // The setter has already put the party on this side, which doesn't list it yet, so nothing else would let it go.
            RefuseJoin(side, party);

            // Its leader is already in, and everyone was told. Without its leader a side can't start or be joined.
            if (party.MobileParty.AttachedTo?.MapEventSide != side) throw;
            return false;
        }
    }

    // An AI party is also held, like a refused walk-in; a player's party keeps its own orders.
    private static void RefuseJoin(MapEventSide side, PartyBase party)
    {
        if (!party.MobileParty.IsPlayerParty())
            RaidAiInterventionSuppression.BlockJoin(side, party);
        else if (party._mapEventSide == side)
            party._mapEventSide = null;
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

        var keepsPartyAfterBattle = AccessTools.Method(typeof(MapEventSidePatches), nameof(KeepsPartyAfterBattle));

        if (getMainParty is null)
            throw new MissingMethodException("Failed to find PartyBase.MainParty getter");

        if (keepsPartyAfterBattle is null)
            throw new MissingMethodException("Failed to find MapEventSidePatches.KeepsPartyAfterBattle");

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

            // After vanilla's "party == PartyBase.MainParty" check, add "if (KeepsPartyAfterBattle(this, party))" to the same
            // skip label, so a kept party still leaves its side and has its rosters cleaned, like the main party.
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

            yield return new CodeInstruction(OpCodes.Ldarg_0);
            yield return new CodeInstruction(OpCodes.Ldarg_1);
            yield return new CodeInstruction(OpCodes.Call, keepsPartyAfterBattle);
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

    // A defeated player party is never destroyed, nor is any party that still has troops after a practice battle.
    internal static bool KeepsPartyAfterBattle(MapEventSide side, PartyBase party)
        => party.MobileParty.IsPlayerParty() || (party.NumberOfAllMembers > 0 && PracticeBattles.IsPractice(side.MapEvent));
}
