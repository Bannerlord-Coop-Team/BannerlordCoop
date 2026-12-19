using Common.Logging;
using GameInterface.CoopSessionData;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.ObjectManager;
using HarmonyLib;
using Serilog;
using System;
using System.Linq;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using static GameInterface.Services.ObjectManager.ObjectManager;

namespace GameInterface.Services.MobileParties.Patches;

[HarmonyPatch(typeof(DisbandPartyAction))]
internal class DisbandPartyActionPatches
{
    private static readonly ILogger Logger = LogManager.GetLogger<DisbandPartyActionPatches>();

    [HarmonyPatch(nameof(DisbandPartyAction.StartDisband))]
    [HarmonyPrefix]
    public static bool PrefixStartDisband(MobileParty disbandParty)
    {
        if (disbandParty == null) return true;
        if (!disbandParty.IsPlayerParty() && !IsSavedCaptiveParty(disbandParty)) return true;

        Logger.Warning("Blocked DisbandPartyAction.StartDisband for player party {StringId}", disbandParty.StringId);

        return false;
    }

    // On a dedicated server OnGameLoadFinished disbands leaderless army members before the player registry
    // is populated. The session is already loaded, so match the party and its owner by their saved ids.
    private static bool IsSavedCaptiveParty(MobileParty party)
    {
        if (party.Army == null || party.IsActive) return false;
        var owner = party.LordPartyComponent?.Owner;
        if (owner?.IsPrisoner != true) return false;
        if (!ContainerProvider.TryResolve<IObjectManager>(out var objects) || objects.Contains(party)) return false;
        if (!ContainerProvider.TryResolve<ICoopSessionProvider>(out var session)) return false;

        return session.CoopSession?.Players?.Any(player => player != null &&
            Compact(player.MobilePartyId, typeof(MobileParty)) == party.StringId &&
            Compact(player.HeroId, typeof(Hero)) == owner.StringId) == true;
    }

    // Vanilla StartDisband without the prefix above, for coop.debug.mobileparty.start_disband
    [HarmonyReversePatch]
    [HarmonyPatch(nameof(DisbandPartyAction.StartDisband))]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void StartDisbandUnguarded(MobileParty disbandParty) =>
        throw new NotSupportedException("StartDisband reverse patch was not installed.");
}
