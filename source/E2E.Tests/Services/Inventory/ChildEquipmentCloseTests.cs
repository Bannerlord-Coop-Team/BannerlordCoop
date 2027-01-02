using Common.Util;
using Coop.Api.Messaging;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Services.Entity;
using GameInterface.Services.Heroes.HeirSelection.Interfaces;
using GameInterface.Services.Heroes.HeirSelection.Messages;
using GameInterface.Services.Inventory.Messages;
using GameInterface.Services.Inventory.TradeSkills.Interfaces;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using HarmonyLib;
using Helpers;
using Moq;
using System.Xml;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Inventory;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Localization;
using TaleWorlds.ObjectSystem;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Inventory;

/// <summary>One inventory close on a son born in this session, before or after inheriting his father's party.</summary>
public class ChildEquipmentCloseTests : IDisposable
{
    private readonly E2ETestEnvironment environment;
    private readonly GameStateManager? previousStates;
    private readonly string partyId;
    private readonly string armorId;
    private EnvironmentInstance Server => environment.Server;
    private EnvironmentInstance Owner => environment.Clients.First();
    private IEnumerable<EnvironmentInstance> Instances => environment.Clients.Prepend(Server);

    public ChildEquipmentCloseTests(ITestOutputHelper output)
    {
        previousStates = GameStateManager._current;
        environment = new E2ETestEnvironment(output);
        partyId = environment.CreateRegisteredObject<MobileParty>();
        armorId = environment.CreateRegisteredObject<ItemObject>();
    }

    public void Dispose()
    {
        GameStateManager._current = previousStates;
        environment.Dispose();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FirstEquipAfterComingOfAge_KeepsArmorOnSon(bool retireFather)
    {
        var player = RegisterFather();
        var childId = DeliverSon(player);
        var handles = EquipmentHandles(Server, childId);
        Assert.Equal(3, handles.Distinct().Count());
        foreach (var client in environment.Clients)
            Assert.Equal(handles, EquipmentHandles(client, childId));

        Server.Call(() =>
        {
            var child = Server.GetRegisteredObject<Hero>(childId);
            child.SetBirthDay(CampaignTime.YearsFromNow(-19));
            new AgingCampaignBehavior().OnHeroComesOfAge(child);
            child.ChangeState(Hero.CharacterStates.Active);
            var party = Server.GetRegisteredObject<MobileParty>(partyId);
            party.MemberRoster.AddToCounts(child.CharacterObject, 1);
            Assert.False(child.IsChild);
        });
        environment.PumpAndFlush();

        if (retireFather)
        {
            // The harness has no encyclopedia text or map camera. Keep the player and party switch live.
            Owner.Call(() => Owner.Resolve<IMessageBroker>().Publish(this, new HeirSelectedForRetirement(
                Hero.MainHero, Owner.GetRegisteredObject<Hero>(childId))), new[]
            {
                AccessTools.Method(typeof(ApplyHeirSelectionActionInterface), "RecordRetirement"),
                AccessTools.Method(typeof(PartyBase), nameof(PartyBase.SetAsCameraFollowParty))
            });
            environment.PumpAndFlush();
        }

        Server.Call(() =>
        {
            var roster = Server.GetRegisteredObject<MobileParty>(partyId).ItemRoster;
            roster.Clear();
            roster.AddToCounts(Server.GetRegisteredObject<ItemObject>(armorId), 1);
        });
        environment.PumpAndFlush();

        var leaderId = retireFather ? childId : player.HeroId;
        foreach (var instance in Instances)
        {
            instance.Call(() =>
            {
                Assert.True(instance.Resolve<IPlayerManager>().TryGetPlayer(player.ControllerId, out var current));
                Assert.Equal(leaderId, current.HeroId);
                Assert.Equal(partyId, current.MobilePartyId);
                var party = instance.GetRegisteredObject<MobileParty>(partyId);
                Assert.Same(instance.GetRegisteredObject<Hero>(leaderId), party.LeaderHero);
                if (instance == Owner) Assert.Same(party.LeaderHero, Hero.MainHero);
                Assert.True(party.MemberRoster.Contains(instance.GetRegisteredObject<Hero>(childId).CharacterObject));
                Assert.Equal(1, party.ItemRoster.GetItemNumber(instance.GetRegisteredObject<ItemObject>(armorId)));
            });
            Assert.Equal(handles, EquipmentHandles(instance, childId));
        }

        var router = Server.Resolve<TestNetworkRouter>();
        router.PauseLink(Owner.NetPeer, Server.NetPeer);
        Owner.Call(() => EquipAndClose(childId));
        Assert.Single(Owner.NetworkSentMessages.GetMessages<CompleteTrade>());
        router.ResumeLink(Owner.NetPeer, Server.NetPeer);
        router.RunUntilIdle();
        environment.PumpAndFlush();

        var close = Assert.Single(Server.InternalMessages.GetMessages<CompleteTrade>());
        Assert.Equal(leaderId, close.HeroId);
        var sets = close.CharacterIdEquipmentsData[childId];
        Assert.Same(Server.GetRegisteredObject<ItemObject>(armorId), sets[0].ItemSlots[(int)EquipmentIndex.Body].Item);
        var results = new List<string>();
        foreach (var instance in Instances)
        {
            instance.Call(() =>
            {
                var son = instance.GetRegisteredObject<Hero>(childId);
                var armor = instance.GetRegisteredObject<ItemObject>(armorId);
                var roster = instance.GetRegisteredObject<MobileParty>(partyId).ItemRoster;
                results.Add($"slot={son.BattleEquipment[EquipmentIndex.Body].Item?.StringId ?? "empty"} roster={roster.GetItemNumber(armor)}");
            });
        }
        Assert.True(results.All(result => result == "slot=son_armor roster=0"),
            $"Sent {string.Join(", ", sets.Select(set => set.EquipmentType))}. Server, owner, observer: {string.Join(", ", results)}");
    }

    private Player RegisterFather()
    {
        Player player = null!;
        Server.Call(() =>
        {
            var father = Server.GetRegisteredObject<MobileParty>(partyId).LeaderHero;
            Assert.True(Server.ObjectManager.TryGetId(father, out var heroId));
            Assert.True(Server.ObjectManager.TryGetId(father.Clan, out var clanId));
            Assert.True(Server.ObjectManager.TryGetId(father.CharacterObject, out var characterId));
            player = new Player("father", heroId, partyId, clanId, characterId, clanId);
            Server.Resolve<ISessionTradePlayerDataInterface>().AddPlayerKeys(heroId);
        });
        foreach (var instance in Instances)
        {
            instance.Call(() =>
            {
                using var scope = new AllowedThread();
                var armor = instance.GetRegisteredObject<ItemObject>(armorId);
                armor.StringId = "son_armor";
                armor.Type = ItemObject.ItemTypeEnum.BodyArmor;
                armor.Name = new TextObject(armor.StringId);
                MBObjectManager.Instance.RegisterObject(armor);

                var party = instance.GetRegisteredObject<MobileParty>(partyId);
                var father = party.LeaderHero;
                father.Clan._banner = new Banner();
                father.SetBirthDay(CampaignTime.YearsFromNow(-40));
                father.Occupation = Occupation.Lord;
                if (!party.MemberRoster.Contains(father.CharacterObject))
                    party.MemberRoster.AddToCounts(father.CharacterObject, 1);
                Assert.True(instance.Resolve<IPlayerManager>().AddPlayer(player));
                if (instance != Owner) return;
                instance.Resolve<IControllerIdProvider>().SetControllerId(player.ControllerId);
                Game.Current.PlayerTroop = father.CharacterObject;
                Campaign.Current.MainParty = party;
            });
        }
        environment.ConnectRegisteredPlayer(Owner, player.ControllerId);
        return player;
    }

    private string DeliverSon(Player player)
    {
        var motherId = environment.CreateRegisteredObject<Hero>();
        string childId = null!;
        Server.Call(() =>
        {
            var father = Server.GetRegisteredObject<Hero>(player.HeroId);
            var mother = Server.GetRegisteredObject<Hero>(motherId);
            var town = GameObjectCreator.CreateInitializedObject<Settlement>();
            town.SetSettlementComponent(GameObjectCreator.CreateInitializedObject<Town>());
            mother.StayingInSettlement = town;

            // A joined character in an older save can lack a civilian template. Keep a battle set so
            // the harness's shared MBEquipmentRoster.EmptyEquipment can't supply a civilian set.
            father.CharacterObject._equipmentRoster = new MBEquipmentRoster();
            father.CharacterObject._equipmentRoster._equipments.Add(father.BattleEquipment);
            var neutral = GameObjectCreator.CreateInitializedObject<CultureObject>();
            // The StringId patch otherwise keeps the generated id and vanilla can't find the fallback.
            using (new AllowedThread())
                neutral.StringId = "neutral_culture";
            Game.Current.ObjectManager.RegisterObject(neutral);
            Assert.Same(neutral, Game.Current.ObjectManager.GetObject<CultureObject>("neutral_culture"));
            neutral.DefaultBattleEquipmentRoster = new MBEquipmentRoster();
            neutral.DefaultBattleEquipmentRoster._equipments.Add(new Equipment(Equipment.EquipmentType.Battle));
            neutral.DefaultCivilianEquipmentRoster = new MBEquipmentRoster();
            // default_civilian_equipment_roster_neutral in sandboxcore_equipment_sets.xml omits equipmentType.
            var xml = new XmlDocument();
            neutral.DefaultCivilianEquipmentRoster.InitEquipment(MBObjectManager.Instance, xml.CreateElement("EquipmentSet"));
            neutral.DefaultStealthEquipmentRoster = new MBEquipmentRoster();
            neutral.DefaultStealthEquipmentRoster._equipments.Add(new Equipment(Equipment.EquipmentType.Stealth));
            father.CharacterObject.Culture.DefaultStealthEquipmentRoster = neutral.DefaultStealthEquipmentRoster;

            // No ModuleData in the harness. Give the child an empty body slot when he comes of age.
            var outfits = new Mock<EquipmentSelectionModel>();
            outfits.Setup(m => m.GetEquipmentForDeliveredOffspring(It.IsAny<Hero>()))
                .Returns(new Equipment(Equipment.EquipmentType.Civilian));
            outfits.Setup(m => m.GetEquipmentForHeroComeOfAge(It.IsAny<Hero>(), It.IsAny<Equipment.EquipmentType>()))
                .Returns((Hero _, Equipment.EquipmentType type) => new Equipment(type));
            Campaign.Current.Models.EquipmentSelectionModel = outfits.Object;
            Campaign.Current.Models.PregnancyModel = Mock.Of<PregnancyModel>(m =>
                m.MaternalMortalityProbabilityInLabor == -1f && m.StillbirthProbability == -1f &&
                m.DeliveringFemaleOffspringProbability == -1f && m.DeliveringTwinsProbability == -1f);

            var behavior = new PregnancyCampaignBehavior();
            var pregnancy = new PregnancyCampaignBehavior.Pregnancy(mother, father, CampaignTime.Now);
            behavior._heroPregnancies.Add(pregnancy);
            mother.IsPregnant = true;
            behavior.CheckOffspringToDeliver(pregnancy);
            var son = Assert.Single(mother.Children);
            Assert.Same(father, son.Father);
            Assert.True(son.IsChild);
            Assert.True(Server.ObjectManager.TryGetId(son, out childId));
        });
        environment.PumpAndFlush();
        return childId;
    }

    private static (string Id, uint Handle)[] EquipmentHandles(EnvironmentInstance instance, string childId)
    {
        var hero = instance.GetRegisteredObject<Hero>(childId);
        return new[] { hero._battleEquipment, hero._civilianEquipment, hero._stealthEquipment }.Select(set =>
        {
            Assert.True(instance.ObjectManager.TryGetId(set, out var id));
            Assert.Same(set, instance.GetRegisteredObject<Equipment>(id));
            return (id, instance.GetHandle(set));
        }).ToArray();
    }

    private void EquipAndClose(string childId)
    {
        var party = Owner.GetRegisteredObject<MobileParty>(partyId);
        var states = Game.Current.GameStateManager;
        states._gameStates.Add(states.CreateState<MapState>());
        GameStateManager._current = states;
        var logic = new InventoryLogic(party, party.LeaderHero.CharacterObject, null);
        var state = states.CreateState<InventoryState>();
        logic.Initialize(new ItemRoster(), party.ItemRoster, party.MemberRoster, isTrading: false, isSpecialActionsPermitted: true,
            party.LeaderHero.CharacterObject, InventoryScreenHelper.InventoryCategoryType.None, null, useBasePrices: true, state.InventoryMode);
        logic.TotalAmountChange = _ => { };
        state.InventoryLogic = logic;
        states._gameStates.Add(state);

        var son = Owner.GetRegisteredObject<Hero>(childId);
        var armor = Owner.GetRegisteredObject<ItemObject>(armorId);
        Assert.Null(son.BattleEquipment[EquipmentIndex.Body].Item);
        logic.AddTransferCommand(TransferCommand.Transfer(1, InventoryLogic.InventorySide.PlayerInventory,
            InventoryLogic.InventorySide.BattleEquipment, new ItemRosterElement(armor, 1),
            EquipmentIndex.None, EquipmentIndex.Body, son.CharacterObject));
        Assert.Same(armor, son.BattleEquipment[EquipmentIndex.Body].Item);
        Assert.Equal(0, party.ItemRoster.GetItemNumber(armor));
        InventoryScreenHelper.CloseScreen(fromCancel: false);
    }
}
