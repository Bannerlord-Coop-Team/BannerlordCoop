using Common;
using Common.Logging;
using Common.Messaging;
using Common.Util;
using GameInterface.Policies;
using GameInterface.Services.Armies.Messages;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Utils;
using HarmonyLib;
using Helpers;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Map;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;
namespace GameInterface.Services.Armies.Patches;

/// <summary>
/// Patches for Army
/// </summary>
[HarmonyPatch(typeof(Army))]
public class ArmyPatches
{
    private static ILogger Logger = LogManager.GetLogger<Kingdom>();
    private static readonly ConditionalWeakTable<Army, object> LongTermBehaviorTextFailures = new();

    [HarmonyPatch(nameof(Army.OnSettlementOwnerChanged))]
    [HarmonyPrefix]
    private static bool OnSettlementOwnerChangedPrefix() => ModInformation.IsServer;

    [HarmonyPatch(nameof(Army.OnAddPartyInternal))]
    [HarmonyPrefix]
    static bool OnAddPartyInternalPrefix(ref Army __instance, MobileParty mobileParty)
    {
        if (CallOriginalPolicy.IsOriginalAllowed()) return true;

        if (ModInformation.IsClient) return false;
        var message = new MobilePartyInArmyAdded(__instance, mobileParty, false);
        MessageBroker.Instance.Publish(mobileParty, message);

        return true;
    }

    // Merging puts a party on its leader's battle side without a join request, so it waits while the leader is in a practice
    // battle. Army.Tick retries the merge every tick, so nothing is logged.
    [HarmonyPatch(nameof(Army.AddPartyToMergedParties))]
    [HarmonyPrefix]
    private static bool AddPartyToMergedPartiesPrefix(Army __instance)
        => ModInformation.IsClient || !PracticeBattles.IsPracticeBattle(__instance.LeaderParty?.MapEvent);

    [HarmonyPatch(nameof(Army.OnRemovePartyInternal))]
    [HarmonyPrefix]
    static bool OnRemovePartyInternalPrefix(Army __instance, MobileParty mobileParty)
    {
        if (CallOriginalPolicy.IsOriginalAllowed()) return true;

        if (ModInformation.IsServer)
        {
            // The dedicated server has no client-controlled party to include in the removal event.
            MessageBroker.Instance.Publish(mobileParty, new MobilePartyInArmyRemoved(__instance, mobileParty, clientMobileParty: null));
            return true;
        }

        if (mobileParty != MobileParty.MainParty) return false;

        // Stop at ClearArmyMembership because the Army setter fires the leave events after this prefix.
        // Unlink before publishing so even an immediate echo finds the party already out of this army.
        using (new AllowedThread())
        {
            if (IsListedMember(mobileParty, __instance))
                DetachParty(mobileParty, __instance);
            ClearArmyMembership(mobileParty, __instance, mobileParty);
        }

        MessageBroker.Instance.Publish(mobileParty, new MobilePartyInArmyRemoved(__instance, mobileParty, clientMobileParty: mobileParty));
        return false;
    }

    [HarmonyPatch(typeof(Army), "set_ArmyOwner")]
    [HarmonyPostfix]
    static void ArmyOwnerSetPostfix(Army __instance)
    {
        if (ModInformation.IsServer || __instance == null) return;

        __instance.UpdateName();

        if (__instance.LeaderParty == null) return;
        if (MobileParty.MainParty == null) return;

        if (__instance.LeaderParty == MobileParty.MainParty)
        {
            var game = Game.Current;
            if (game?.GameStateManager == null) return;

            var mapState = game.GameStateManager.GameStates?.OfType<MapState>().SingleOrDefault();
            mapState?.OnArmyCreated(MobileParty.MainParty);
        }
    }
    [HarmonyPatch(typeof(Army), "set_Kingdom")]
    [HarmonyPrefix]
    public static bool ArmySetKingdomPrefix(Army __instance, Kingdom value)
    {
        if (CallOriginalPolicy.IsOriginalAllowed()) return true;
        if (ModInformation.IsClient) return false;
        var message = new SetArmyKingdom(__instance, value);
        MessageBroker.Instance.Publish(__instance, message);
        return true;
    }

    [HarmonyPatch(typeof(Army), nameof(Army.Gather))]
    [HarmonyPrefix]
    public static bool GatherPrefix(Army __instance, Settlement initialHostileSettlement, MBReadOnlyList<MobileParty> partiesToCallToArmy = null)
    {
        Settlement gatheringPoint = null;
        if (!__instance.LeaderParty.IsPlayerParty())
        {
            __instance.FindBestGatheringSettlementAndMoveTheLeader(initialHostileSettlement);
            if (partiesToCallToArmy == null)
            {
                goto IL_93;
            }
            using (List<MobileParty>.Enumerator enumerator = partiesToCallToArmy.GetEnumerator())
            {
                while (enumerator.MoveNext())
                {
                    MobileParty mobileParty = enumerator.Current;
                    mobileParty.Army = __instance;
                }
                goto IL_93;
            }
        }
        Settlement settlement;
        if ((settlement = SettlementHelper.FindNearestSettlementToMobileParty(__instance.LeaderParty, __instance.LeaderParty.NavigationCapability, (Settlement x) => x.IsFortification || x.IsVillage)) == null)
        {
            CampaignVec2 position = __instance.LeaderParty.Position;
            settlement = SettlementHelper.FindNearestSettlementToPoint(position, null);
        }
        gatheringPoint = settlement;
    IL_93:
        GatherArmyAction.Apply(__instance.LeaderParty, gatheringPoint);
        return false;
    }

    /// <summary>
    /// Replaces IsMainParty to IsPlayerParty
    /// </summary>
    [HarmonyPatch(nameof(Army.GetLongTermBehaviorText))]
    [HarmonyPrefix]
    private static bool GetLongTermBehaviorTextPrefix(Army __instance, bool setWithLink, ref TextObject __result)
    {
        if (__instance.LeaderParty.IsPlayerParty())
        {
            __result = __instance.GetLongTermBehaviorTextForPlayerParty();
        }
        else if (ModInformation.IsClient)
        {
            try
            {
                __result = __instance.GetLongTermBehaviorTextForAILeadedParty(setWithLink);
            }
            catch (NullReferenceException)
            {
                LongTermBehaviorTextFailures.GetValue(__instance, army =>
                {
                    Logger.Error("Unable to render long-term behavior text for army {ArmyName}", army.Name);
                    return new object();
                });
                __result = TextObject.GetEmpty();
            }
        }
        else
        {
            return true;
        }
        return false;
    }
    /// <summary>
    /// Replaces MobileParty.MainParty to __instance.LeaderParty
    /// </summary>
    [HarmonyPatch(nameof(Army.GetLongTermBehaviorTextForPlayerParty))]
    [HarmonyPrefix]
    private static bool GetLongTermBehaviorTextForPlayerPartyPrefix(Army __instance, ref TextObject __result)
    {
        if (__instance.LeaderParty.TargetSettlement != null && __instance.LeaderParty.CurrentSettlement != __instance.LeaderParty.TargetSettlement)
        {
            __result = GameTexts.FindText("str_army_going_to_settlement", null);
            __result.SetTextVariable("SETTLEMENT_NAME", __instance.LeaderParty.Ai.AiBehaviorPartyBase.Name);
        }
        else if (__instance.LeaderParty.CurrentSettlement != null)
        {
            __result = GameTexts.FindText("str_army_waiting_in_settlement", null);
            __result.SetTextVariable("SETTLEMENT_NAME", __instance.LeaderParty.CurrentSettlement.Name);
        }
        else if (__instance.LeaderParty.TargetParty != null)
        {
            __result = new TextObject("{=P4QFKVSU}Moving to {TARGET_PARTY}.", null);
            __result.SetTextVariable("TARGET_PARTY", __instance.LeaderParty.TargetParty.Name);
        }
        else if (__instance.LeaderParty.IsMoving)
        {
            __result = new TextObject("{=b9TbdM9A}Moving to a point.", null);
        }
        else
        {
            __result = new TextObject("{=RClxLG6N}Holding.", null);
        }
        return false;
    }
    /// <summary>
    /// This helps update the army speed
    /// </summary>
    [HarmonyPatch(typeof(MobileParty), nameof(MobileParty.AttachedTo), MethodType.Setter)]
    [HarmonyPostfix]
    private static void Soasdoasd(MobileParty __instance, MobileParty value)
    {
        value?.UpdateVersionNo();
    }

    public static void AddMobilePartyInArmy(MobileParty mobileParty, Army army)
    {
        GameThread.RunSafe(() =>
        {
            if (army._parties.Contains(mobileParty)) return;
            mobileParty._army = army;
            army._parties.Add(mobileParty);
            mobileParty.Ai.RethinkAtNextHourlyTick = true;
            if (ModInformation.IsServer)
            {
                CampaignEventDispatcher.Instance.OnPartyJoinedArmy(mobileParty);
            }
            CampaignEventDispatcher.Instance.OnArmyOverlaySetDirty();
            mobileParty.Party.SetVisualAsDirty();
        });
    }

    public static void RemoveMobilePartyInArmy(MobileParty mobileParty, Army army, MobileParty clientMobileParty)
    {
        GameThread.RunSafe(() => RemoveMobilePartyInArmyImmediate(mobileParty, army, clientMobileParty));
    }

    internal static void RemoveMobilePartyInArmyImmediate(
        MobileParty mobileParty,
        Army army,
        MobileParty clientMobileParty)
    {
        if (!IsListedMember(mobileParty, army))
        {
            ReleaseHalfRemovedParty(mobileParty, army, clientMobileParty);
            return;
        }
        DetachParty(mobileParty, army);
        bool condition = false;
        if (ModInformation.IsServer) // only let the server destroy, autoregistry will then sync destruction to the client
        {
            // the disband below runs while this party is out of _parties but still linked to the army,
            // so it must not release it as half removed; FinishArmyLeave below is its one leave
            var previousLeavingParty = partyLeavingArmy;
            partyLeavingArmy = mobileParty;
            try
            {
                if (army.LeaderParty == mobileParty && !army._armyIsDispersing)
                {
                    army.FinishArmyObjective();
                    condition = true;
                    DisbandArmyAction.ApplyByLeaderPartyRemoved(army);
                }
                if (((army != null) ? army.LeaderParty : null) == mobileParty)
                {
                    if (!condition)
                    {
                        army.FinishArmyObjective();
                    }
                    if (!army._armyIsDispersing)
                    {
                        Army army2 = mobileParty.Army;
                        if (((army2 != null) ? army2.LeaderParty.LeaderHero : null) == null)
                        {
                            DisbandArmyAction.ApplyByArmyLeaderIsDead(mobileParty.Army);
                        }
                        else
                        {
                            DisbandArmyAction.ApplyByObjectiveFinished(mobileParty.Army);
                        }
                    }
                }
                else if (army.Parties.Count == 0 && !army._armyIsDispersing)
                {
                    if (mobileParty.Army != null && clientMobileParty?.Army != null && mobileParty.Army == clientMobileParty?.Army && (clientMobileParty?.LeaderHero?.IsPrisoner ?? false))
                    {
                        DisbandArmyAction.ApplyByPlayerTakenPrisoner(army);
                    }
                    else
                    {
                        DisbandArmyAction.ApplyByNotEnoughParty(army);
                    }
                }
                // Mainplayer cant have an army with only itself
                if (army.LeaderParty == clientMobileParty && army.Parties.Count <= 1)
                {
                    DisbandArmyAction.ApplyByNotEnoughParty(army);
                }
            }
            finally
            {
                partyLeavingArmy = previousLeavingParty;
            }
        }
        FinishArmyLeave(mobileParty, army, clientMobileParty);
    }

    // Removes the party from the army roster and detaches it from the leader.
    private static void DetachParty(MobileParty mobileParty, Army army)
    {
        army.LeaderParty.UpdateVersionNo();
        mobileParty.Ai.SetInitiative(1f, 1f, 24f);
        army._parties.Remove(mobileParty);
        if (ModInformation.IsServer)
        {
            CampaignEventDispatcher.Instance.OnPartyRemovedFromArmy(mobileParty);
        }
        CampaignEventDispatcher.Instance.OnArmyOverlaySetDirty();
        mobileParty.AttachedTo = null;
    }

    // The end of leaving an army, shared by a normal removal, a removal of a party left half removed
    // (#3892) and a disband that finds one. It runs after the server disband block, so a half removed
    // party never reruns the disband checks.
    private static void FinishArmyLeave(MobileParty mobileParty, Army army, MobileParty clientMobileParty)
    {
        ClearArmyMembership(mobileParty, army, clientMobileParty);
        if (mobileParty == MobileParty.MainParty)
        {
            Game.Current.GameStateManager.LastOrDefault<MapState>()?.OnLeaveArmy();
        }
        CampaignEventDispatcher.Instance.OnPartyLeftArmy(mobileParty, army);
    }

    // Clears the party-side army link and refreshes the presentation before leave events fire.
    private static void ClearArmyMembership(MobileParty mobileParty, Army army, MobileParty clientMobileParty)
    {
        if (army.LeaderParty != null && mobileParty.AttachedTo == army.LeaderParty)
        {
            mobileParty.AttachedTo = null;
        }
        if (mobileParty == MobileParty.MainParty)
        {
            if (Hero.MainHero.IsPrisoner && Hero.MainHero.PartyBelongedToAsPrisoner != null)
            {
                Hero.MainHero.PartyBelongedToAsPrisoner.SetAsCameraFollowParty();
            }
            else
            {
                Campaign.Current.CameraFollowParty = mobileParty.Party;
            }
        }
        mobileParty.Party.SetVisualAsDirty();
        if (clientMobileParty != null)
        {
            mobileParty.Party.UpdateVisibilityAndInspected(clientMobileParty.Position, 0f);
        }
        if (!mobileParty.IsPlayerParty())
        {
            mobileParty.Ai.RethinkAtNextHourlyTick = true;
        }
        mobileParty._army = null;
    }

    // The party a normal removal is taking out of an army while the server disbands it. It is out of
    // _parties but still linked, and its removal finishes the leave itself.
    private static MobileParty partyLeavingArmy;

    private static bool IsAttachedToLeader(MobileParty mobileParty, Army army) =>
        army.LeaderParty != null && mobileParty.AttachedTo == army.LeaderParty;

    // A stale entry, listed twice or in an army the party already left, is dropped without a leave. Its leave would
    // strip the party from its real army, and vanilla's removal notification reads the army name of a party with none
    private static bool IsListedMember(MobileParty mobileParty, Army army)
    {
        if (!army._parties.Contains(mobileParty)) return false;
        if (mobileParty._army == army) return true;

        Logger.Warning("Dropping stale entry of {PartyId} from army {ArmyName}", mobileParty.StringId, army.Name);
        army._parties.Remove(mobileParty);
        return false;
    }

    // A removal that stopped after _parties.Remove (#3892) leaves the party linked to this army but out
    // of its list, so the normal removal and both disband paths would skip it. A party that joined
    // another army since then only keeps a stale attachment to this army's leader, so it loses that
    // attachment and keeps its new army.
    private static void ReleaseHalfRemovedParty(MobileParty mobileParty, Army army, MobileParty clientMobileParty)
    {
        if (mobileParty == partyLeavingArmy || army._parties.Contains(mobileParty)) return;

        if (mobileParty._army == army || (mobileParty._army == null && IsAttachedToLeader(mobileParty, army)))
        {
            Logger.Warning("Finishing the army leave of {PartyId}, left half removed from army {ArmyName}", mobileParty.StringId, army.Name);
            FinishArmyLeave(mobileParty, army, clientMobileParty);
        }
        else if (IsAttachedToLeader(mobileParty, army))
        {
            Logger.Warning("Detaching {PartyId} from the leader of army {ArmyName}, it is already in army {CurrentArmyName}", mobileParty.StringId, army.Name, mobileParty._army.Name);
            mobileParty.AttachedTo = null;
        }
    }

    /// <summary>
    /// Releases every party left half removed from <paramref name="army"/>. Called when the army
    /// disbands, on the server before vanilla disperses it and on clients when it is destroyed,
    /// since afterwards the army is deregistered and nothing can address those parties anymore.
    /// </summary>
    internal static void ReleaseHalfRemovedParties(Army army)
    {
        var parties = Campaign.Current?.CampaignObjectManager?.MobileParties;
        if (parties == null) return;

        var clientMobileParty = ModInformation.IsClient ? MobileParty.MainParty : null;
        foreach (var party in parties.Where(party => party != null && (party._army == army || IsAttachedToLeader(party, army))).ToList())
        {
            ReleaseHalfRemovedParty(party, army, clientMobileParty);
        }
    }

    [HarmonyPatch(nameof(Army.DisperseInternal))]
    [HarmonyPrefix]
    private static void DisperseInternalPrefix(Army __instance)
    {
        // clients clean up in ArmyRegistry.OnClientDestroyed instead
        if (ModInformation.IsClient || __instance._armyIsDispersing) return;

        ReleaseHalfRemovedParties(__instance);
    }
    public static void SetAiBehaviorObject(Army army, IMapPoint mapPoint)
    {
        using (new AllowedThread())
        {
            // Set field directly to avoid StopTrackingTargetSettlement/StartTrackingTargetSettlement
            // which are serverside ai behaviors not needed on client
            army._aiBehaviorObject = mapPoint;
        }
    }
}
[HarmonyPatch]
internal class ArmyMainPartyComparisonPatch
{
    [HarmonyTargetMethods]
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Army), nameof(Army.CheckArmyDispersion));
        yield return AccessTools.Method(typeof(Army), nameof(Army.HourlyTick));
    }

    [HarmonyTranspiler]
    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        => MainPartyComparisonTranspiler.ReplaceMainPartyComparisonsWithIsPlayerParty(instructions);
}
