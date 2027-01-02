using GameInterface.Services.Heroes.Patches;
using HarmonyLib;
using System;
using TaleWorlds.CampaignSystem;
using Detail = TaleWorlds.CampaignSystem.Actions.DeclareWarAction.DeclareWarDetail;

namespace GameInterface.Services.Issues.Framework.Dispatch;

/// <summary>Preserve the initiating hero while the server relays a declaration to each quest owner.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnWarDeclared))]
internal class QuestWarInitiatorPatches
{
    // The relay's postfix substitutes each quest owner before calling their listener.
    [field: ThreadStatic]
    internal static Hero Initiator { get; private set; }

    private static void Prefix(out Hero __state)
    {
        __state = Initiator;
        Initiator = ResolvedMainHeroContext.ResolvedMainHero;
    }

    private static void Finalizer(Hero __state) => Initiator = __state;

    internal static Detail DetailForOwner(Detail detail, Hero initiator, Hero owner) =>
        detail == Detail.CausedByPlayerHostility && initiator != owner ? Detail.Default : detail;
}
