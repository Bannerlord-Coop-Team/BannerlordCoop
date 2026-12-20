using Common.Messaging;
using GameInterface.Services.Heroes.Messages;
using HarmonyLib;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.SaveSystem;
using TaleWorlds.SaveSystem.Load;

namespace GameInterface.Services.Save.Patches;

[HarmonyPatch(typeof(SaveManager), "Load", new Type[] { typeof(string), typeof(ISaveDriver), typeof(bool) })]
internal class LoadPatches
{
    internal static void Postfix(Game __instance, ref LoadResult __result, ref string saveName)
    {
        if (__result.Successful)
        {
            // Campaign.Current is not set to the loaded campaign yet; the load result's root Game already holds it.
            var campaignId = ((__result.Root as Game)?.GameType as Campaign)?.UniqueGameId;
            MessageBroker.Instance.Publish(__instance, new GameLoaded(saveName, campaignId));
        }
    }
}
