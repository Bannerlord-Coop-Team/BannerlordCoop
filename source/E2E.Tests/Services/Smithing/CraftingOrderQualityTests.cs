using Autofac;
using Common.Messaging;
using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Services.Issues;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using GameInterface.Services.Smithing.Interfaces;
using GameInterface.Services.Smithing.Messages;
using HarmonyLib;
using Moq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.CampaignSystem.CraftingSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Localization;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Smithing;

/// <summary>Verifies the server judges and pays for a smithing order using the quality the client rolled.</summary>
public class CraftingOrderQualityTests : IDisposable
{
    private const string ControllerId = "smith";
    private const string TemplateId = "e2e_quality_template";
    private const string ModifierId = "e2e_quality_modifier";
    private const string OrderId = "e2e_quality_order";
    private const string SwordUsageId = "e2e_sword_usage";
    private const int OrderReward = 1000;
    private const int OrderedSwingDamage = 50;

    private delegate bool TryGetCraftingBehavior(out CraftingCampaignBehavior behavior);

    private readonly E2ETestEnvironment environment;
    private readonly Mock<ICraftingCampaignBehaviorInterface> craftingInterface = new();

    private EnvironmentInstance Server => environment.Server;
    private EnvironmentInstance Client => environment.Clients.First();

    public CraftingOrderQualityTests(ITestOutputHelper output)
    {
        // Forging needs real crafting pieces, so only the forged item is faked.
        craftingInterface
            .Setup(x => x.TryGetCraftingBehavior(out It.Ref<CraftingCampaignBehavior>.IsAny))
            .Returns(new TryGetCraftingBehavior((out CraftingCampaignBehavior behavior) =>
            {
                behavior = Campaign.Current.GetCampaignBehavior<CraftingCampaignBehavior>();
                return true;
            }));

        environment = new E2ETestEnvironment(output, configureDependencies: builder =>
            builder.RegisterInstance(craftingInterface.Object).As<ICraftingCampaignBehaviorInterface>());
    }

    public void Dispose() => environment.Dispose();

    [Theory]
    [InlineData(45, 15, 1020, true)]
    [InlineData(55, -10, 500, false)]
    public void ClientCraftsOrder_ServerAppliesRolledQualityToPayAndResult(
        int craftedSwingDamage, int modifierDamage, int expectedPay, bool expectedSuccess)
    {
        var partyId = environment.CreateRegisteredObject<MobileParty>();
        var ownerId = environment.CreateRegisteredObject<Hero>();
        var settlementId = environment.CreateRegisteredObject<Settlement>();
        var townId = environment.CreateRegisteredObject<Town>();
        string smithId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetId(Server.GetRegisteredObject<MobileParty>(partyId).LeaderHero, out smithId));
            Assert.True(Server.Resolve<IPlayerManager>().AddPlayer(new Player(ControllerId, smithId, partyId, "", "")));
        });
        environment.ConnectRegisteredPlayer(Client, ControllerId);

        foreach (var instance in environment.Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                using var scope = new AllowedThread();
                instance.CreateRegisteredObject<CraftingTemplate>(TemplateId).BuildOrders = Array.Empty<PieceData>();
                var order = instance.CreateRegisteredObject<CraftingOrder>(OrderId);
                instance.CreateRegisteredObject<ItemModifier>(ModifierId).Damage = modifierDamage;

                var behavior = new CraftingCampaignBehavior();
                var orders = new CraftingCampaignBehavior.CraftingOrderSlots();
                orders.AddTownOrder(order);
                behavior._craftingOrders.Add(instance.GetRegisteredObject<Town>(townId), orders);
                Campaign.Current.AddCampaignBehaviorManager(new CampaignBehaviorManager(new CampaignBehaviorBase[] { behavior }));
            });
        }

        var goldBefore = 0;
        var relationBefore = 0;
        Server.Call(() =>
        {
            using var scope = new AllowedThread();
            var smith = Server.GetRegisteredObject<Hero>(smithId);
            var owner = Server.GetRegisteredObject<Hero>(ownerId);
            Server.GetRegisteredObject<Settlement>(settlementId).Town = Server.GetRegisteredObject<Town>(townId);
            owner.Clan = null;
            owner.Occupation = Occupation.Artisan;
            smith.SetPerkValueInternal(DefaultPerks.Crafting.ExperiencedSmith, true);

            var template = Server.GetRegisteredObject<CraftingTemplate>(TemplateId);
            var usage = ObjectHelper.SkipConstructor<WeaponDescription>();
            usage.StringId = SwordUsageId;
            template.WeaponDescriptions = new[] { usage };
            var stats = Enumerable.Repeat(-1f, (int)CraftingTemplate.CraftingStatTypes.NumStatTypes).ToArray();
            stats[(int)CraftingTemplate.CraftingStatTypes.SwingDamage] = 200f;
            template._statDataValues = new[] { stats };

            var order = Server.GetRegisteredObject<CraftingOrder>(OrderId);
            order.OrderOwner = owner;
            order.PreCraftedWeaponDesignItem = CreateSword(template, OrderedSwingDamage);
            AccessTools.Field(typeof(CraftingOrder), nameof(CraftingOrder.BaseGoldReward)).SetValue(order, OrderReward);

            var models = Campaign.Current.Models.GetGameModels().Append(new ArtisanPriceModel()).ToList();
            Campaign.Current._gameModels = new GameModels(models);

            var behavior = Campaign.Current.GetCampaignBehavior<CraftingCampaignBehavior>();
            var craftedId = behavior.GetNextCraftedItemId();
            behavior._craftedItemCount--;
            Assert.True(Server.ObjectManager.AddExisting(craftedId, CreateSword(template, craftedSwingDamage)));
            var forged = true;
            craftingInterface
                .Setup(x => x.CreateCraftedWeaponInternal(
                    behavior, smith, template, null, It.IsAny<WeaponDesignElement[]>(), It.IsAny<ItemModifier>(),
                    null, false, It.IsAny<TextObject>(), It.IsAny<string>(), craftedId, out forged))
                .Returns(100);

            goldBefore = smith.Gold;
            relationBefore = smith.GetBaseHeroRelation(owner);
        });

        Client.Call(() =>
        {
            CreatedCraftedWeaponInternal request;
            using (new AllowedThread())
            {
                var design = CreateDesign(Client.GetRegisteredObject<CraftingTemplate>(TemplateId));
                var smith = Client.GetRegisteredObject<Hero>(smithId);
                request = new CreatedCraftedWeaponInternal(
                    false, smith, new TextObject("Sword"), null, design,
                    Client.GetRegisteredObject<ItemModifier>(ModifierId), smith, ObjectHelper.SkipConstructor<Crafting>(),
                    Client.GetRegisteredObject<CraftingOrder>(OrderId), Client.GetRegisteredObject<Settlement>(settlementId), "request");
            }
            Client.Resolve<IMessageBroker>().Publish(this, request);
        });

        Server.Call(() =>
        {
            var smith = Server.GetRegisteredObject<Hero>(smithId);
            var owner = Server.GetRegisteredObject<Hero>(ownerId);
            var relationGain = expectedSuccess ? (int)DefaultPerks.Crafting.ExperiencedSmith.SecondaryBonus : 0;

            Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkCompleteOrderClients>());
            Assert.Equal(expectedPay, smith.Gold - goldBefore);
            Assert.Equal(relationGain, smith.GetBaseHeroRelation(owner) - relationBefore);
        });
    }

    private static WeaponDesign CreateDesign(CraftingTemplate template)
    {
        var pieces = Enumerable.Range(0, (int)CraftingPiece.PieceTypes.NumberOfPieceTypes)
            .Select(type => WeaponDesignElement.GetInvalidPieceForType((CraftingPiece.PieceTypes)type))
            .ToArray();
        return new WeaponDesign(template, new TextObject("Sword"), pieces, "e2e_sword_design");
    }

    private static ItemObject CreateSword(CraftingTemplate template, int swingDamage)
    {
        var item = ObjectHelper.SkipConstructor<ItemObject>();
        var weapon = ObjectHelper.SkipConstructor<WeaponComponentData>();
        weapon.WeaponDescriptionId = SwordUsageId;
        weapon.SwingDamageType = DamageTypes.Cut;
        weapon.ThrustDamageType = DamageTypes.Invalid;
        weapon.SwingDamage = swingDamage;

        var component = new WeaponComponent(item);
        component.AddWeapon(weapon, null);
        item.ItemComponent = component;
        item.WeaponDesign = CreateDesign(template);
        item.Name = new TextObject("Sword");
        item.TierfOverride = 2f;
        item.Value = OrderReward;
        return item;
    }
}
