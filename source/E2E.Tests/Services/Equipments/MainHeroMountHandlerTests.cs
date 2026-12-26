using Coop.Api.Messaging;
using Common.Util;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.MockEngine;
using E2E.Tests.Services.MapEvents;
using GameInterface.Services.Equipments.Messages;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using HarmonyLib;
using SandBox.Missions.MissionLogics;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using TaleWorlds.ObjectSystem;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Equipments;

/// <summary>
/// Covers a client's main hero losing or laming their horse in a mission, which the server applies for every machine.
/// </summary>
public class MainHeroMountHandlerTests : MapEventTestBase
{
    public MainHeroMountHandlerTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData(MountLoss.Lost)]
    [InlineData(MountLoss.Lamed)]
    public void MainHeroMountKilled_ServerAndEveryClientHoldTheResult(MountLoss loss)
    {
        var client = TestEnvironment.Clients.First();

        var partyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var horseId = TestEnvironment.CreateRegisteredObject<ItemObject>();
        var harnessId = TestEnvironment.CreateRegisteredObject<ItemObject>();

        foreach (var instance in TestEnvironment.Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                // Roster packets resolve items through the native catalog, as a loaded campaign does
                MBObjectManager.Instance.RegisterObject(instance.GetRegisteredObject<ItemObject>(harnessId));

                // A loaded campaign registers every modifier under its vanilla id
                Assert.True(instance.ObjectManager.AddExisting(MainHeroMountKilled.LameHorseModifierId, ObjectHelper.SkipConstructor<ItemModifier>()));
            });
        }

        string? heroId = null;
        Server.Call(() =>
        {
            var party = Server.GetRegisteredObject<MobileParty>(partyId);
            var hero = party.LeaderHero;
            Assert.Same(party, hero.PartyBelongedTo);
            Assert.True(Server.ObjectManager.TryGetId(hero, out heroId));
            Assert.True(Server.Resolve<IPlayerManager>().AddPlayer(new Player("mount-rider", heroId, partyId, "", "")));

            hero.BattleEquipment[EquipmentIndex.Horse] = new EquipmentElement(Server.GetRegisteredObject<ItemObject>(horseId));
            hero.BattleEquipment[EquipmentIndex.HorseHarness] = new EquipmentElement(Server.GetRegisteredObject<ItemObject>(harnessId));
        });
        TestEnvironment.ConnectRegisteredPlayer(client, "mount-rider");

        client.Call(() => client.Resolve<IMessageBroker>().Publish(this,
            new MainHeroMountKilled(client.GetRegisteredObject<Hero>(heroId!), usesCivilianEquipment: false, loss)));
        TestEnvironment.FlushCoalescer();

        foreach (var instance in TestEnvironment.Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                var party = instance.GetRegisteredObject<MobileParty>(partyId);
                var equipment = party.LeaderHero.BattleEquipment;
                var harness = instance.GetRegisteredObject<ItemObject>(harnessId);

                if (loss == MountLoss.Lost)
                {
                    Assert.Null(equipment[EquipmentIndex.Horse].Item);
                    Assert.Null(equipment[EquipmentIndex.HorseHarness].Item);
                    Assert.Equal(1, party.ItemRoster.GetItemNumber(harness));
                }
                else
                {
                    Assert.Same(instance.GetRegisteredObject<ItemObject>(horseId), equipment[EquipmentIndex.Horse].Item);
                    Assert.Same(instance.GetRegisteredObject<ItemModifier>(MainHeroMountKilled.LameHorseModifierId), equipment[EquipmentIndex.Horse].ItemModifier);
                    Assert.Same(harness, equipment[EquipmentIndex.HorseHarness].Item);
                    Assert.Equal(0, party.ItemRoster.GetItemNumber(harness));
                }
            });
        }
    }

    [Fact]
    public void HorseReportedLostInPracticeBattle_IsKeptOnTheServer_WhileAnOrdinaryBattleTakesIt()
    {
        var ordinary = CreateServerMapEvent();
        var practice = CreateServerMapEvent();
        MarkPracticeBattle(Server, practice.MapEventId);
        var horseId = TestEnvironment.CreateRegisteredObject<ItemObject>();

        bool KeepsHorse(EnvironmentInstance client, string controllerId, MapEventContext battle)
        {
            string? heroId = null;
            Server.Call(() =>
            {
                var hero = Server.GetRegisteredObject<MobileParty>(battle.AttackerPartyId).LeaderHero;
                Assert.True(Server.ObjectManager.TryGetId(hero, out heroId));
                Assert.Same(Server.GetRegisteredObject<MapEvent>(battle.MapEventId), hero.PartyBelongedTo.MapEvent);
                hero.BattleEquipment[EquipmentIndex.Horse] = new EquipmentElement(Server.GetRegisteredObject<ItemObject>(horseId));
            });
            RegisterAsPlayerParty(controllerId, heroId!, battle.AttackerPartyId);
            TestEnvironment.ConnectRegisteredPlayer(client, controllerId);

            client.Call(() => client.Resolve<IMessageBroker>().Publish(this,
                new MainHeroMountKilled(client.GetRegisteredObject<Hero>(heroId!), usesCivilianEquipment: false, MountLoss.Lost)));

            var kept = false;
            Server.Call(() => kept = Server.GetRegisteredObject<Hero>(heroId!).BattleEquipment[EquipmentIndex.Horse].Item != null);
            return kept;
        }

        Assert.False(KeepsHorse(Clients.First(), "ordinary-rider", ordinary));
        Assert.True(KeepsHorse(Clients.Last(), "practice-rider", practice));
    }

    [Fact]
    public void HorseKilledInAPracticeMission_IsNotReportedLost_EvenOnceTheServerEndedTheBattle()
    {
        var client = TestEnvironment.Clients.First();
        var ordinary = CreateServerMapEvent();
        var practice = CreateServerMapEvent();
        MarkPracticeBattle(client, practice.MapEventId);
        var heroId = TestEnvironment.CreateRegisteredObject<Hero>();
        var horseId = TestEnvironment.CreateRegisteredObject<ItemObject>();
        using var fixture = new MissionEngineFixture();

        int LossesReportedAfter(MapEventContext battle)
        {
            EnterMission(client, battle.MapEventId);
            DestroyServerMapEvent(battle.MapEventId);
            client.InternalMessages.Clear();
            client.Call(() =>
            {
                Assert.False(client.ObjectManager.TryGetObject<MapEvent>(battle.MapEventId, out _));
                var hero = client.GetRegisteredObject<Hero>(heroId);
                Game.Current.PlayerTroop = hero.CharacterObject;
                GiveLameHorse(hero, client.GetRegisteredObject<ItemObject>(horseId));
                KillMainHeroMount(fixture, client);
            }, MapEventDisabledMethods.Append(AccessTools.Method(typeof(MBInformationManager), nameof(MBInformationManager.AddQuickInformation))));
            return client.InternalMessages.GetMessages<MainHeroMountKilled>().Count();
        }

        Assert.Equal(1, LossesReportedAfter(ordinary));
        Assert.Equal(0, LossesReportedAfter(practice));
    }

    // A horse that is already lame is always lost, whatever the roll.
    private static void GiveLameHorse(Hero hero, ItemObject horse)
    {
        var lame = ObjectHelper.SkipConstructor<ItemModifier>();
        // Only an allowed thread may name an object.
        using (new AllowedThread())
        {
            lame.StringId = MainHeroMountKilled.LameHorseModifierId;
            hero.BattleEquipment[EquipmentIndex.Horse] = new EquipmentElement(horse, lame);
        }
        Assert.Equal(MainHeroMountKilled.LameHorseModifierId, hero.BattleEquipment[EquipmentIndex.Horse].ItemModifier.StringId);
    }

    // Runs the game's own mount logic for the main hero's horse, killed in a new mission.
    private static void KillMainHeroMount(MissionEngineFixture fixture, EnvironmentInstance client)
    {
        var horse = fixture.CreateMission(client).SpawnMount();
        Assert.True(AgentMirror.TryGet(horse, out var mirror));
        NativeAgentFields.Back(horse, mirror);
        var logic = ObjectHelper.SkipConstructor<MountAgentLogic>();
        logic._mainHeroMountAgent = horse;

        logic.OnAgentRemoved(horse, null, AgentState.Killed, default);
    }
}
