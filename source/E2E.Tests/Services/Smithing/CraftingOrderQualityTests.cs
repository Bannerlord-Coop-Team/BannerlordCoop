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
    // 45 + 15 = 60 beats the ordered 50 by 20%, and a tenth of that is added to the 1000 reward.
    [InlineData(45, 15, 1020, true)]
    // 55 - 10 = 45 misses the ordered 50, so half the reward is paid, uncut because both swords have the same value.
    [InlineData(55, -10, 500, false)]
    public void ClientCraftsOrder_ServerAppliesRolledQualityToPayAndResult(
        int craftedSwingDamage, int modifierDamage, int expectedPay, bool expectedSuccess)
    {
        var smithId = CreateSmith();
        var ownerId = environment.CreateRegisteredObject<Hero>();
        var settlementId = environment.CreateRegisteredObject<Settlement>();
        var townId = environment.CreateRegisteredObject<Town>();

        foreach (var instance in environment.Clients.Prepend(Server))
        {
            instance.Call(() => FileOrder(instance, townId, modifierDamage));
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
            Campaign.Current.Models.TradeItemPriceFactorModel = new ArtisanPriceModel();

            var template = Server.GetRegisteredObject<CraftingTemplate>(TemplateId);
            JudgeOnlySwingDamage(template);
            SetOrderTerms(owner, CreateSword(template, OrderedSwingDamage));
            FakeForgedItem(smith, template, CreateSword(template, craftedSwingDamage));

            goldBefore = smith.Gold;
            relationBefore = smith.GetBaseHeroRelation(owner);
        });

        Client.Call(() => Client.Resolve<IMessageBroker>().Publish(this, CreateClientRequest(smithId, settlementId)));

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

    private string CreateSmith()
    {
        var partyId = environment.CreateRegisteredObject<MobileParty>();
        string smithId = null;
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetId(Server.GetRegisteredObject<MobileParty>(partyId).LeaderHero, out smithId));
            Assert.True(Server.Resolve<IPlayerManager>().AddPlayer(new Player(ControllerId, smithId, partyId, "", "")));
        });
        environment.ConnectRegisteredPlayer(Client, ControllerId);
        return smithId;
    }

    private static void FileOrder(EnvironmentInstance instance, string townId, int modifierDamage)
    {
        using var scope = new AllowedThread();
        instance.CreateRegisteredObject<CraftingTemplate>(TemplateId).BuildOrders = Array.Empty<PieceData>();
        instance.CreateRegisteredObject<ItemModifier>(ModifierId).Damage = modifierDamage;

        var orders = new CraftingCampaignBehavior.CraftingOrderSlots();
        orders.AddTownOrder(instance.CreateRegisteredObject<CraftingOrder>(OrderId));
        var behavior = new CraftingCampaignBehavior();
        behavior._craftingOrders.Add(instance.GetRegisteredObject<Town>(townId), orders);
        Campaign.Current.AddCampaignBehaviorManager(new CampaignBehaviorManager(new CampaignBehaviorBase[] { behavior }));
    }

    private static void JudgeOnlySwingDamage(CraftingTemplate template)
    {
        var usage = ObjectHelper.SkipConstructor<WeaponDescription>();
        usage.StringId = SwordUsageId;
        template.WeaponDescriptions = new[] { usage };

        // Vanilla skips stats with a negative value, so only swing damage is judged.
        var stats = Enumerable.Repeat(-1f, (int)CraftingTemplate.CraftingStatTypes.NumStatTypes).ToArray();
        stats[(int)CraftingTemplate.CraftingStatTypes.SwingDamage] = 200f;
        template._statDataValues = new[] { stats };
    }

    private void SetOrderTerms(Hero owner, ItemObject orderedSword)
    {
        var order = Server.GetRegisteredObject<CraftingOrder>(OrderId);
        order.OrderOwner = owner;
        order.PreCraftedWeaponDesignItem = orderedSword;
        AccessTools.Field(typeof(CraftingOrder), nameof(CraftingOrder.BaseGoldReward)).SetValue(order, OrderReward);
    }

    private void FakeForgedItem(Hero smith, CraftingTemplate template, ItemObject forgedSword)
    {
        // Peek at the id the server takes next, so the faked item is registered under it.
        var behavior = Campaign.Current.GetCampaignBehavior<CraftingCampaignBehavior>();
        var craftedId = behavior.GetNextCraftedItemId();
        behavior._craftedItemCount--;

        Assert.True(Server.ObjectManager.AddExisting(craftedId, forgedSword));
        var succeeded = true;
        craftingInterface
            .Setup(x => x.CreateCraftedWeaponInternal(
                behavior, smith, template, null, It.IsAny<WeaponDesignElement[]>(), It.IsAny<ItemModifier>(),
                null, false, It.IsAny<TextObject>(), It.IsAny<string>(), craftedId, out succeeded))
            .Returns(100);
    }

    private CreatedCraftedWeaponInternal CreateClientRequest(string smithId, string settlementId)
    {
        using var scope = new AllowedThread();
        var smith = Client.GetRegisteredObject<Hero>(smithId);
        return new CreatedCraftedWeaponInternal(
            isFreeMode: false,
            craftingHero: smith,
            name: new TextObject("Sword"),
            cultureObject: null,
            weaponDesign: CreateDesign(Client.GetRegisteredObject<CraftingTemplate>(TemplateId)),
            weaponModifier: Client.GetRegisteredObject<ItemModifier>(ModifierId),
            playerHero: smith,
            craftingLogic: ObjectHelper.SkipConstructor<Crafting>(),
            craftingOrder: Client.GetRegisteredObject<CraftingOrder>(OrderId),
            currentSettlement: Client.GetRegisteredObject<Settlement>(settlementId),
            clientRequestId: "request");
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
