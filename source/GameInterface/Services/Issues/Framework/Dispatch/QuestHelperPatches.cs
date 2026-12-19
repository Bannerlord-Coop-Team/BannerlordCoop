using HarmonyLib;
using Helpers;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.Issues.Framework.Dispatch;

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(QuestHelper), nameof(QuestHelper.CheckMinorMajorCoercion))]
internal class QuestHelperPatches
{
    [HarmonyPrefix]
    private static bool CheckMinorMajorCoercionPrefix()
    {
        // A captive owner with no party cannot be the attacker, and vanilla's PartyBase.MainParty would throw. Skipping returns false.
        return MobileParty.MainParty != null;
    }
}
