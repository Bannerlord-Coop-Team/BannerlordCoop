using Common.Util;
using Coop.Api.Messaging;
using Coop.Core.Server.Connections.Messages;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.MockEngine;
using E2E.Tests.Util;
using GameInterface.Services.MapEvents.Messages;
using HarmonyLib;
using SandBox.GameComponents;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace E2E.Tests.Services.MapEvents;

/// <summary>How a client learns that a battle is practice, also after its battle menu or mission is already open.</summary>
public partial class PracticeBattleTests
{
    [Fact]
    public void PlayersEnteringTheCampaign_AreToldWhichBattlesArePractice_AlsoWhenTheirMissionIsAlreadyOpen()
    {
        var rejoiner = Clients.First();
        var bystander = Clients.Last();
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var practice = CreateBattleOfConnectedPlayer(rejoiner, "PracticeRejoiner");
        var ordinary = CreateBattleOfConnectedPlayer(bystander, "OrdinaryRejoiner");
        MarkPracticeBattle(Server, practice.MapEventId);
        // A returning player's mission can open before the marks that follow their catch-up.
        EnterMission(rejoiner, practice.MapEventId);
        using var fixture = new MissionEngineFixture();
        // The battle reached every client before the server marked it, and the mark did not go with it.
        Assert.True(DeathChance(fixture, rejoiner, troopId) > 0f);

        // The bystander is told too, because that player may join the practice battle.
        Server.Call(() =>
        {
            foreach (var client in new[] { rejoiner, bystander })
                Server.Resolve<IMessageBroker>().Publish(this, new PlayerCampaignSynchronized(client.NetPeer));
        });
        Server.PumpGameThread();
        rejoiner.PumpGameThread();
        bystander.PumpGameThread();

        Assert.Equal(0f, DeathChance(fixture, rejoiner, troopId));
        foreach (var client in new[] { rejoiner, bystander })
        {
            Assert.True(IsPracticeBattle(client, practice.MapEventId));
            Assert.False(IsPracticeBattle(client, ordinary.MapEventId));
        }
    }

    // The sandbox model's chance that a downed troop of this kind dies in the client's current mission.
    private float DeathChance(MissionEngineFixture fixture, EnvironmentInstance client, string troopId)
    {
        var chance = 0f;
        client.Call(() =>
        {
            // The sandbox knockout model asks the party healing model for the survival chance.
            client.UseModels(new DefaultPartyHealingModel());
            var victim = SpawnTroop(fixture.CreateMission(client), client.GetRegisteredObject<CharacterObject>(troopId));
            chance = new SandboxAgentDecideKilledOrUnconsciousModel().GetAgentStateProbability(null, victim, DamageTypes.Cut, default, out _);
        }, MapEventDisabledMethods);
        return chance;
    }

    [Fact]
    public void LatePracticeMark_ReopensTheOpenBattleMenuOfThatBattleOnce()
    {
        var client = Clients.First();
        var practice = CreateServerMapEvent();
        var otherPractice = CreateServerMapEvent();
        SetMockPlayerEncounter(client, practice.DefenderPartyId, practice.MapEventId);
        OpenBattleMenu(client);
        using var menus = RecordMenuSwitches();

        ReceiveMark(client, otherPractice.MapEventId);
        Assert.Empty(menus.MenusFor(client));

        ReceiveMark(client, practice.MapEventId);
        Assert.True(IsPracticeBattle(client, practice.MapEventId));
        Assert.Equal(new[] { "encounter" }, menus.MenusFor(client));

        // A second mark changes nothing for a player who has it.
        ReceiveMark(client, practice.MapEventId);
        Assert.Single(menus.MenusFor(client));
    }

    [Fact]
    public void LatePracticeMark_LeavesTheBattleMenuUnderAMissionAlone()
    {
        var client = Clients.First();
        var practice = CreateServerMapEvent();
        SetMockPlayerEncounter(client, practice.DefenderPartyId, practice.MapEventId);
        OpenBattleMenu(client);
        OpenMission(client);
        using var menus = RecordMenuSwitches();

        ReceiveMark(client, practice.MapEventId);

        Assert.True(IsPracticeBattle(client, practice.MapEventId));
        Assert.Empty(menus.MenusFor(client));
    }

    // The campaign map with the battle menu on it.
    private static void OpenBattleMenu(EnvironmentInstance client) => client.Call(() =>
    {
        var map = Game.Current.GameStateManager.CreateState<MapState>();
        map._menuContext = ObjectHelper.SkipConstructor<MenuContext>();
        map._menuContext.GameMenu = ObjectHelper.SkipConstructor<GameMenu>();
        map._menuContext.GameMenu.StringId = "encounter";
        Game.Current.GameStateManager._gameStates.Add(map);
    });

    // A mission on top of whatever is open.
    private static void OpenMission(EnvironmentInstance client)
        => client.Call(() => Game.Current.GameStateManager._gameStates.Add(ObjectHelper.SkipConstructor<MissionState>()));

    private static MethodCallRecorder RecordMenuSwitches()
        => new(Priority.First, AccessTools.Method(typeof(GameMenu), nameof(GameMenu.SwitchToMenu)));

    private void ReceiveMark(EnvironmentInstance client, string mapEventId)
    {
        client.SimulateMessage(Server.NetPeer, new NetworkPracticeBattleMarked(mapEventId));
        client.PumpGameThread();
    }
}
