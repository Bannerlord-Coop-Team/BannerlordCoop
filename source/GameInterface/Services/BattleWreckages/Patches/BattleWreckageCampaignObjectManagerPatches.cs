using Common;
using Common.Messaging;
using GameInterface.Services.BattleWreckages.Messages;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.BattleWreckages;

namespace GameInterface.Services.BattleWreckages.Patches;

[HarmonyPatch(typeof(CampaignObjectManager))]
internal class BattleWreckageCampaignObjectManagerPatches
{
    /// <summary>
    /// Runs after the constructor, so clients already have the wreckage's field values when this arrives.
    /// The client's map visual reads the position and type once, when the wreckage is added
    /// </summary>
    [HarmonyPatch(nameof(CampaignObjectManager.AddWreckage))]
    [HarmonyPostfix]
    public static void AddWreckagePostfix(BattleWreckage battleWreckage)
    {
        // Clients add wreckages in BattleWreckageCampaignBehaviorInterface.AddWreckageToMap
        if (ModInformation.IsClient) return;

        MessageBroker.Instance.Publish(battleWreckage, new BattleWreckageAdded(battleWreckage));
    }
}
