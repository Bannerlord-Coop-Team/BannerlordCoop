using E2E.Tests.Environment;
using GameInterface.Services.MapEvents.Data;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.TroopRosters.Data;
using HarmonyLib;
using Helpers;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using TaleWorlds.ObjectSystem;

namespace E2E.Tests.Util;

/// <summary>Stages a won battle's loot, the server's result message for it and stand-ins for the loot screens.</summary>
internal static class BattleLootStaging
{
    /// <summary>
    /// Creates an item on every instance that a loot message can carry. The packets resolve authored items through the
    /// native catalog, as a loaded campaign does.
    /// </summary>
    public static string CreateLootItem(E2ETestEnvironment environment)
    {
        var itemId = environment.CreateRegisteredObject<ItemObject>();
        foreach (var instance in environment.Clients.Prepend(environment.Server))
        {
            instance.Call(() =>
            {
                var item = instance.GetRegisteredObject<ItemObject>(itemId);
                item.StringId = "battle_result_loot";
                MBObjectManager.Instance.RegisterObject(item);
            });
        }

        return itemId;
    }

    /// <summary>Builds the server's result message for one winner, with loot only for that winner's own party.</summary>
    public static NetworkCommitMapEventResults CreateWinnerResult(
        string mapEventId, string mapEventPartyId, BattleSideEnum side,
        ItemRosterElement? item = null, TroopRosterElementData? freedTroops = null, TroopRosterElementData? prisoners = null)
    {
        var items = new Dictionary<string, ItemRosterElement[]>();
        if (item != null)
            items[mapEventPartyId] = new[] { item.Value };

        return new NetworkCommitMapEventResults(mapEventId, winningSide: side, playerSide: side, mapEventPartyId,
            new NetworkPlayerLootData(items, lootedMembers: ToLoot(freedTroops), lootedPrisoners: ToLoot(prisoners)));

        Dictionary<string, TroopRosterData> ToLoot(TroopRosterElementData? troops)
        {
            var loot = new Dictionary<string, TroopRosterData>();
            if (troops != null)
                loot[mapEventPartyId] = new TroopRosterData(new[] { troops.Value });
            return loot;
        }
    }

    /// <summary>Runs <paramref name="test"/> with stand-ins for the prisoner and item screens.</summary>
    public static void WithLootScreenStandIns(Action test)
    {
        var harmony = new Harmony($"loot-screens.{Guid.NewGuid()}");
        try
        {
            harmony.Patch(AccessTools.Method(typeof(PartyScreenHelper), nameof(PartyScreenHelper.OpenScreenAsLoot)),
                prefix: new HarmonyMethod(typeof(BattleLootStaging), nameof(OpenLootPartyScreen)));
            harmony.Patch(AccessTools.Method(typeof(InventoryScreenHelper), nameof(InventoryScreenHelper.OpenScreenAsLoot)),
                prefix: new HarmonyMethod(typeof(BattleLootStaging), nameof(OpenLootInventoryScreen)));
            test();
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    public static bool OpenLootPartyScreen()
    {
        var states = Game.Current.GameStateManager;
        states._gameStates.Add(states.CreateState<PartyState>());
        return false;
    }

    public static bool OpenLootInventoryScreen(Dictionary<PartyBase, ItemRoster> itemRostersToLoot)
    {
        Assert.True(itemRostersToLoot[PartyBase.MainParty].Sum(item => item.Amount) > 0);
        var states = Game.Current.GameStateManager;
        states._gameStates.Add(states.CreateState<InventoryState>());
        return false;
    }
}
