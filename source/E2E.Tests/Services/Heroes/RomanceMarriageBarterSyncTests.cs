using Common.Commands;
using Common.Util;
using Common.Network;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Services.MapEvents;
using E2E.Tests.Util;
using GameInterface.Services.Barters;
using GameInterface.Services.Barters.Messages;
using GameInterface.Services.Barters.Patches;
using GameInterface.Services.Entity;
using GameInterface.Services.MapEvents;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using GameInterface.Services.UI.Notifications.Messages;
using HarmonyLib;
using SandBox.CampaignBehaviors;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.BarterSystem;
using TaleWorlds.CampaignSystem.BarterSystem.Barterables;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.CampaignBehaviors.BarterBehaviors;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.SceneInformationPopupTypes;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Heroes;

public class RomanceMarriageBarterSyncTests : MapEventTestBase
{
    private static SceneNotificationData? shownMarriageScene;

    public RomanceMarriageBarterSyncTests(ITestOutputHelper output) : base(output)
    {
    }

    [Fact]
    public void MarriageBarterResult_WithoutMatchingRequest_DoesNotChangePlayerGold()
    {
        const int authoritativeGold = 640;
        var client = Clients.First();

        client.Call(() =>
        {
            using (new AllowedThread())
                Hero.MainHero.Gold = 1000;
        });

        client.SimulateMessage(
            Server.NetPeer,
            new NetworkMarriageBarterResult(
                "counterparty-hero",
                "hero-being-proposed-to",
                "proposing-hero",
                true,
                authoritativeGold));

        client.Call(() => Assert.Equal(1000, Hero.MainHero.Gold));
    }

    [Fact]
    public void MarriageBarterPresentation_AppliesAuthoritativePlayerGoldImmediately()
    {
        const int authoritativeGold = 640;
        var client = Clients.First();

        client.Call(() =>
        {
            using (new AllowedThread())
                Hero.MainHero.Gold = 1000;

            client.Resolve<IBarterClientPresentation>().SynchronizeMainHeroGold(authoritativeGold);
            Assert.Equal(authoritativeGold, Hero.MainHero.Gold);
        });
    }

    [Fact]
    public void HeroesMarriedNotification_ForMainHero_RestoresCultureAndShowsMarriageScene()
    {
        var client = Clients.First();
        var playerHeroId = TestEnvironment.CreateRegisteredObject<Hero>();
        var spouseId = TestEnvironment.CreateRegisteredObject<Hero>();
        var harmony = new Harmony($"e2e.marriage-scene.{Guid.NewGuid():N}");
        shownMarriageScene = null;

        SetMainHero(playerHeroId);
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(client.ObjectManager.TryGetObject<Hero>(spouseId, out var spouse));
            BasicCharacterObject playerCharacter = playerHero.CharacterObject;
            using (new AllowedThread())
            {
                playerHero.Spouse = spouse;
                spouse.Spouse = playerHero;
                playerCharacter.Culture = null;
            }
            Assert.NotNull(playerHero.Culture);
            Assert.Null(playerCharacter._culture);
            harmony.Patch(
                AccessTools.Method(
                    typeof(MBInformationManager),
                    nameof(MBInformationManager.ShowSceneNotification),
                    new[] { typeof(SceneNotificationData) }),
                prefix: new HarmonyMethod(
                    typeof(RomanceMarriageBarterSyncTests),
                    nameof(CaptureMarriageScene)));
            // The log entry builds encyclopedia links, which need an EncyclopediaManager this environment doesn't have
            harmony.Patch(
                AccessTools.Method(
                    typeof(DefaultLogsCampaignBehavior),
                    nameof(DefaultLogsCampaignBehavior.OnHeroesMarried)),
                prefix: new HarmonyMethod(
                    typeof(RomanceMarriageBarterSyncTests),
                    nameof(SkipMarriageLogEntry)));
        });

        try
        {
            client.SimulateMessage(
                Server.NetPeer,
                new NetworkNotifyHeroesMarried(playerHeroId, spouseId, showNotification: true));

            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
                Assert.True(client.ObjectManager.TryGetObject<Hero>(spouseId, out var spouse));
                Assert.Same(playerHero.Culture, ((BasicCharacterObject)playerHero.CharacterObject).Culture);
                Assert.NotNull(spouse.Culture);
                Assert.NotNull(((BasicCharacterObject)spouse.CharacterObject).Culture);
                Assert.IsType<MarriageSceneNotificationItem>(shownMarriageScene);
            });
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    [Fact]
    public void DefaultCutscenesBehavior_OnServer_DoesNotRegisterMarriageScene()
    {
        var playerHeroId = TestEnvironment.CreateRegisteredObject<Hero>();
        var spouseId = TestEnvironment.CreateRegisteredObject<Hero>();
        var harmony = new Harmony($"e2e.server-marriage-scene.{Guid.NewGuid():N}");
        shownMarriageScene = null;

        SetMainHero(playerHeroId);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(spouseId, out var spouse));
            using (new AllowedThread())
            {
                playerHero.Spouse = spouse;
                spouse.Spouse = playerHero;
            }
            harmony.Patch(
                AccessTools.Method(
                    typeof(MBInformationManager),
                    nameof(MBInformationManager.ShowSceneNotification),
                    new[] { typeof(SceneNotificationData) }),
                prefix: new HarmonyMethod(
                    typeof(RomanceMarriageBarterSyncTests),
                    nameof(CaptureMarriageScene)));
        });

        try
        {
            Server.Call(() =>
            {
                new DefaultCutscenesCampaignBehavior().RegisterEvents();
                CampaignEventDispatcher.Instance.OnBeforeHeroesMarried(
                    Hero.MainHero,
                    Hero.MainHero.Spouse,
                    showNotification: true);
            });

            Server.Call(() => Assert.Null(shownMarriageScene));
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    private static bool CaptureMarriageScene(SceneNotificationData data)
    {
        shownMarriageScene = data;
        return false;
    }

    private static bool SkipMarriageLogEntry() => false;

    [Fact]
    public void LordBarterConclusion_OnServer_DoesNotRunConversationPresentation()
    {
        var harmony = new Harmony($"e2e.server-barter-conclusion.{Guid.NewGuid():N}");
        harmony.Patch(
            AccessTools.Method(
                typeof(ConversationManager),
                nameof(ConversationManager.FindMatchingTextOrNull),
                new[] { typeof(string), typeof(CharacterObject) }),
            prefix: new HarmonyMethod(
                typeof(RomanceMarriageBarterSyncTests),
                nameof(ThrowOnBarterConclusionPresentation)));

        try
        {
            Server.Call(() => new LordConversationsCampaignBehavior().OnBarterAccepted(
                Hero.MainHero,
                Hero.MainHero,
                new List<Barterable>()));
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    private static void ThrowOnBarterConclusionPresentation(string id)
    {
        if (id == "str_barter_agreed")
            throw new NullReferenceException("Server conversation presentation was invoked.");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PersonalMarriageBarter_ModelChoosesNeitherClan_RejectsBeforeChangingSpousesOrGold(bool missingClan)
    {
        const int initialPlayerGold = 1_000_000;
        const int offeredGold = 250_000;

        var client = Clients.First();
        var player = CreatePartyWithRegisteredLeader();
        var counterparty = CreatePartyWithRegisteredLeader();
        var spouseId = TestEnvironment.CreateRegisteredObject<Hero>();
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var requestId = Guid.NewGuid().ToString("N");
        var otherClanId = TestEnvironment.CreateRegisteredObject<Clan>();

        RegisterPlayer(client, player.HeroId, player.MobilePartyId);
        SetMainHero(player.HeroId);

        Server.Call(() =>
        {
            new GoldBarterBehavior().RegisterEvents();
            Campaign.Current.Models.MarriageModel = new OtherClanMarriageModel(
                missingClan ? null : Server.GetRegisteredObject<Clan>(otherClanId));

            Assert.True(Server.ObjectManager.TryGetObject<Hero>(player.HeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(counterparty.HeroId, out var counterpartyHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(spouseId, out var spouse));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));

            playerHero.SetBirthDay(CampaignTime.YearsFromNow(-30f));
            spouse.SetBirthDay(CampaignTime.YearsFromNow(-25f));
            playerHero.Occupation = Occupation.Lord;
            spouse.Occupation = Occupation.Lord;
            spouse.IsFemale = !playerHero.IsFemale;
            spouse.Clan = counterpartyHero.Clan;
            playerHero.Gold = initialPlayerGold;
            counterpartyHero.Gold = 50;

            playerParty.CurrentSettlement = settlement;
            counterpartyHero.PartyBelongedTo = null;
            counterpartyHero.StayingInSettlement = settlement;

            Romance.SetRomanticState(playerHero, spouse, Romance.RomanceLevelEnum.CoupleAgreedOnMarriage);
        });
        Server.NetworkSentMessages.Clear();

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkAuthorizeMarriageBarter(
            requestId, counterparty.HeroId, MarriageConversationContext.Settlement, settlementId,
            spouseId, player.HeroId)));

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestMarriageBarter(
            counterparty.HeroId, MarriageConversationContext.Settlement, settlementId,
            spouseId, player.HeroId,
            new[]
            {
                new MarriageBarterTerm(
                    MarriageBarterTermType.Gold, player.HeroId, objectId: null,
                    itemModifierId: null, itemModifierNull: true, amount: offeredGold),
            },
            requestId)));
        TestEnvironment.FlushCoalescer();

        var result = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkMarriageBarterResult>());
        Assert.False(result.Accepted);
        Assert.Equal("The marriage did not complete.", result.Reason);
        Assert.Equal(initialPlayerGold, result.PlayerGold);
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                var playerHero = instance.GetRegisteredObject<Hero>(player.HeroId);
                Assert.Null(playerHero.Spouse);
                Assert.Null(instance.GetRegisteredObject<Hero>(spouseId).Spouse);
                Assert.Equal(initialPlayerGold, playerHero.Gold);
                Assert.Equal(50, instance.GetRegisteredObject<Hero>(counterparty.HeroId).Gold);
            });
        }
    }

    /// <summary>Exercises the active model contract without changing the barterable or action.</summary>
    private sealed class OtherClanMarriageModel : DefaultMarriageModel
    {
        private readonly Clan? clan;

        public OtherClanMarriageModel(Clan? clan) => this.clan = clan;

        public override Clan GetClanAfterMarriage(Hero firstHero, Hero secondHero) => clan!;
    }

    [Fact]
    public void MarriageAction_ModelAllowsCompanionInSameClan_KeepsCompanionAndMarriesOnEveryPeer()
    {
        var player = CreatePartyWithRegisteredLeader();
        var companionId = TestEnvironment.CreateRegisteredObject<Hero>();
        RegisterPlayer(Clients.First(), player.HeroId, player.MobilePartyId);
        SetMainHero(player.HeroId);

        Server.Call(() =>
        {
            var hero = Server.GetRegisteredObject<Hero>(player.HeroId);
            var companion = Server.GetRegisteredObject<Hero>(companionId);
            hero.SetBirthDay(CampaignTime.YearsFromNow(-30f));
            companion.SetBirthDay(CampaignTime.YearsFromNow(-25f));
            hero.Occupation = Occupation.Lord;
            companion.Occupation = Occupation.Wanderer;
            companion.IsFemale = !hero.IsFemale;
            companion.CompanionOf = hero.Clan;
            Campaign.Current.Models.MarriageModel = new CompanionMarriageModel();

            MarriageAction.Apply(hero, companion);
        });
        TestEnvironment.FlushCoalescer();

        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                var hero = instance.GetRegisteredObject<Hero>(player.HeroId);
                var companion = instance.GetRegisteredObject<Hero>(companionId);
                Assert.Same(hero.Clan, companion.CompanionOf);
                Assert.Same(hero, companion.Spouse);
                Assert.Same(companion, hero.Spouse);
                Assert.Equal(Romance.RomanceLevelEnum.Marriage, Romance.GetRomanticLevel(hero, companion));
            });
        }
    }

    /// <summary>Allows a companion through vanilla's eligibility check without replacing its clan choice.</summary>
    private sealed class CompanionMarriageModel : DefaultMarriageModel
    {
        public override bool IsSuitableForMarriage(Hero maidenOrSuitor) =>
            maidenOrSuitor.CompanionOf != null || base.IsSuitableForMarriage(maidenOrSuitor);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    public void PersonalMarriageBarter_ConversationContext_ValidatesPresenceAndAppliesAuthorizedOffer(
        bool selfArranged,
        bool settlementConversation,
        bool counterpartyLeaves)
    {
        const int initialPlayerGold = 1_000_000;
        const int initialCounterpartyGold = 50;
        const int offeredGold = 500_000;

        var client = Clients.First();
        var player = CreatePartyWithRegisteredLeader();
        var counterparty = CreatePartyWithRegisteredLeader();
        var spouseId = TestEnvironment.CreateRegisteredObject<Hero>();
        var settlementId = settlementConversation
            ? TestEnvironment.CreateRegisteredObject<Settlement>()
            : null;

        RegisterPlayer(client, player.HeroId, player.MobilePartyId);
        SetMainHero(player.HeroId);

        Server.Call(() =>
        {
            new GoldBarterBehavior().RegisterEvents();

            Assert.True(Server.ObjectManager.TryGetObject<Hero>(player.HeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(counterparty.HeroId, out var counterpartyHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(spouseId, out var spouse));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(counterparty.MobilePartyId, out var counterpartyParty));

            playerHero.SetBirthDay(CampaignTime.YearsFromNow(-30f));
            spouse.SetBirthDay(CampaignTime.YearsFromNow(-25f));
            playerHero.Occupation = Occupation.Lord;
            spouse.Occupation = Occupation.Lord;
            spouse.IsFemale = !playerHero.IsFemale;
            spouse.Clan = counterpartyHero.Clan;
            playerHero.Gold = initialPlayerGold;
            counterpartyHero.Gold = initialCounterpartyGold;
            Assert.True(
                Campaign.Current.Models.MarriageModel.IsCoupleSuitableForMarriage(playerHero, spouse),
                $"PlayerCanMarry={playerHero.CanMarry()}, SpouseCanMarry={spouse.CanMarry()}, " +
                $"PlayerLord={playerHero.IsLord}, SpouseLord={spouse.IsLord}, " +
                $"PlayerActive={playerHero.IsActive}, SpouseActive={spouse.IsActive}, " +
                $"PlayerAge={playerHero.Age}, SpouseAge={spouse.Age}, " +
                $"PlayerLeader={playerHero.Clan?.Leader == playerHero}, SpouseLeader={spouse.Clan?.Leader == spouse}, " +
                $"SameGender={playerHero.IsFemale == spouse.IsFemale}");
            if (settlementConversation)
            {
                Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
                playerParty.CurrentSettlement = settlement;
                counterpartyHero.PartyBelongedTo = null;
                counterpartyHero.StayingInSettlement = settlement;
                Assert.Null(counterpartyHero.PartyBelongedTo);
            }
            else
            {
                Assert.True(ConversationPartyHold.TryEngage(
                    Server.Resolve<ConversationPartyTracker>(),
                    client.NetPeer,
                    player.PartyId,
                    counterpartyParty,
                    counterparty.PartyId,
                    engagerIsDefender: true));
            }
        });
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(player.HeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(spouseId, out var spouse));
            var romanceLevel = selfArranged
                ? Romance.RomanceLevelEnum.MatchMadeByFamily
                : Romance.RomanceLevelEnum.CoupleAgreedOnMarriage;
            Romance.SetRomanticState(
                playerHero,
                spouse,
                romanceLevel);
            Assert.Equal(romanceLevel, Romance.GetRomanticLevel(playerHero, spouse));
            Assert.False(BarterManager.Instance.LastBarterIsAccepted);
        });
        Server.NetworkSentMessages.Clear();

        var heroBeingProposedToId = selfArranged ? player.HeroId : spouseId;
        var proposingHeroId = selfArranged ? spouseId : player.HeroId;
        var requestId = Guid.NewGuid().ToString("N");
        var conversationContext = settlementConversation
            ? MarriageConversationContext.Settlement
            : MarriageConversationContext.MapParty;
        var conversationContextId = settlementConversation ? settlementId : counterparty.PartyId;

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkAuthorizeMarriageBarter(
            requestId,
            counterparty.HeroId,
            conversationContext,
            conversationContextId,
            heroBeingProposedToId,
            proposingHeroId)));
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkMarriageBarterResult>());

        if (counterpartyLeaves)
        {
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<Hero>(
                    counterparty.HeroId,
                    out var counterpartyHero));
                counterpartyHero.StayingInSettlement = null;
            });
        }

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestMarriageBarter(
            counterparty.HeroId,
            conversationContext,
            conversationContextId,
            heroBeingProposedToId,
            proposingHeroId,
            new[]
            {
                new MarriageBarterTerm(
                    MarriageBarterTermType.Gold,
                    player.HeroId,
                    objectId: null,
                    itemModifierId: null,
                    itemModifierNull: true,
                    amount: offeredGold),
            },
            requestId)));
        TestEnvironment.FlushCoalescer();

        var result = Server.NetworkSentMessages.GetMessages<NetworkMarriageBarterResult>().Single();
        if (counterpartyLeaves)
        {
            Assert.False(result.Accepted);
            Assert.Contains("conversation is no longer active", result.Reason);
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<Hero>(player.HeroId, out var playerHero));
                Assert.True(Server.ObjectManager.TryGetObject<Hero>(counterparty.HeroId, out var counterpartyHero));
                Assert.True(Server.ObjectManager.TryGetObject<Hero>(spouseId, out var spouse));
                Assert.Null(playerHero.Spouse);
                Assert.Null(spouse.Spouse);
                Assert.Equal(initialPlayerGold, playerHero.Gold);
                Assert.Equal(initialCounterpartyGold, counterpartyHero.Gold);
            });
            return;
        }

        Assert.True(result.Accepted, result.Reason);
        Assert.Equal(heroBeingProposedToId, result.HeroBeingProposedToId);
        Assert.Equal(proposingHeroId, result.ProposingHeroId);
        Assert.Equal(requestId, result.RequestId);
        Assert.Equal(initialPlayerGold - offeredGold, result.PlayerGold);

        Server.Call(() => Assert.False(BarterManager.Instance.LastBarterIsAccepted));

        AssertMarriageAndGold(
            Server,
            player.HeroId,
            spouseId,
            counterparty.HeroId,
            initialPlayerGold - offeredGold,
            initialCounterpartyGold + offeredGold,
            assertMainHero: true);
        foreach (var environmentClient in Clients)
        {
            AssertMarriageAndGold(
                environmentClient,
                player.HeroId,
                spouseId,
                counterparty.HeroId,
                initialPlayerGold - offeredGold,
                initialCounterpartyGold + offeredGold,
                assertMainHero: true);
        }

        if (!settlementConversation)
        {
            Server.Call(() => ConversationPartyHold.EndEngagement(
                Server.Resolve<ConversationPartyTracker>(),
                client.NetPeer));
        }
        Server.PumpGameThread();
    }

    /// <summary>
    /// Vanilla lists the counterparty's gold even when they have none, capped at 0, so clicking it
    /// offers 0 gold. That term moves nothing, so the marriage offer is still sent without it and accepted.
    /// </summary>
    [Fact]
    public void PersonalMarriageBarter_CounterpartyGoldOfferedAtZero_IsSentWithoutItAndAccepted()
    {
        const int initialPlayerGold = 1_000_000;
        const int offeredGold = 500_000;

        var client = Clients.First();
        var player = CreatePartyWithRegisteredLeader();
        var counterparty = CreatePartyWithRegisteredLeader();
        var spouseId = TestEnvironment.CreateRegisteredObject<Hero>();
        var tracker = Server.Resolve<ConversationPartyTracker>();

        RegisterPlayer(client, player.HeroId, player.MobilePartyId);
        SetMainHero(player.HeroId);
        Server.Call(() =>
        {
            new GoldBarterBehavior().RegisterEvents();

            Assert.True(Server.ObjectManager.TryGetObject<Hero>(player.HeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(counterparty.HeroId, out var counterpartyHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(spouseId, out var spouse));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(counterparty.MobilePartyId, out var counterpartyParty));

            playerHero.SetBirthDay(CampaignTime.YearsFromNow(-30f));
            spouse.SetBirthDay(CampaignTime.YearsFromNow(-25f));
            playerHero.Occupation = Occupation.Lord;
            spouse.Occupation = Occupation.Lord;
            spouse.IsFemale = !playerHero.IsFemale;
            spouse.Clan = counterpartyHero.Clan;
            playerHero.Gold = initialPlayerGold;
            counterpartyHero.Gold = 0;
            Romance.SetRomanticState(playerHero, spouse, Romance.RomanceLevelEnum.CoupleAgreedOnMarriage);
            Assert.True(ConversationPartyHold.TryEngage(
                tracker, client.NetPeer, player.PartyId, counterpartyParty, counterparty.PartyId, engagerIsDefender: true));
        });
        TestEnvironment.FlushCoalescer();
        client.NetworkSentMessages.Clear();
        Server.NetworkSentMessages.Clear();

        try
        {
            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<Hero>(player.HeroId, out var playerHero));
                Assert.True(client.ObjectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var playerParty));
                Assert.True(client.ObjectManager.TryGetObject<Hero>(counterparty.HeroId, out var counterpartyHero));
                Assert.True(client.ObjectManager.TryGetObject<MobileParty>(counterparty.MobilePartyId, out var counterpartyParty));
                Assert.True(client.ObjectManager.TryGetObject<Hero>(spouseId, out var spouse));

                var barter = new BarterData(playerHero, counterpartyHero, playerParty.Party, counterpartyParty.Party, null);
                var marriage = new MarriageBarterable(playerHero, playerParty.Party, spouse, playerHero);
                marriage.SetIsOffered(true);
                barter.AddBarterable<OtherBarterGroup>(marriage, isContextDependent: true);
                // CurrentAmount = 1 is what BarterItemVM sets on every listed barterable.
                var playerGold = new GoldBarterable(playerHero, counterpartyHero, playerParty.Party, counterpartyParty.Party, initialPlayerGold) { CurrentAmount = offeredGold };
                var counterpartyGold = new GoldBarterable(counterpartyHero, playerHero, counterpartyParty.Party, playerParty.Party, 0) { CurrentAmount = 1 };
                Assert.Equal(0, counterpartyGold.CurrentAmount);
                foreach (var gold in new[] { playerGold, counterpartyGold })
                {
                    gold.SetIsOffered(true);
                    barter.AddBarterable<GoldBarterGroup>(gold);
                }

                BarterManager.Instance.BeginPlayerBarter(barter);
                BarterManager.Instance.ApplyAndFinalizePlayerBarter(playerHero, counterpartyHero, barter);
            });
            TestEnvironment.FlushCoalescer();

            var request = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestMarriageBarter>());
            var term = Assert.Single(request.Terms);
            Assert.Equal((int)MarriageBarterTermType.Gold, term.Type);
            Assert.Equal(player.HeroId, term.OwnerHeroId);
            Assert.Equal(offeredGold, term.Amount);
            var result = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkMarriageBarterResult>());
            Assert.True(result.Accepted, result.Reason);
            Assert.Equal(initialPlayerGold - offeredGold, result.PlayerGold);
        }
        finally
        {
            client.Call(MarriageBarterPatch.ClearPendingRequest);
            Server.Call(() => ConversationPartyHold.EndEngagement(tracker, client.NetPeer));
        }

        Server.PumpGameThread();
    }

    public enum Interruption { None, BeforeClanChange, AfterRomanceChange, AfterGoldTransfer }

    [Theory]
    [InlineData(Romance.RomanceLevelEnum.Untested, Interruption.None)]
    [InlineData(Romance.RomanceLevelEnum.FailedInPracticalities, Interruption.None)]
    [InlineData(Romance.RomanceLevelEnum.Untested, Interruption.BeforeClanChange)]
    [InlineData(Romance.RomanceLevelEnum.Untested, Interruption.AfterRomanceChange)]
    [InlineData(Romance.RomanceLevelEnum.Untested, Interruption.AfterGoldTransfer)]
    public void ArrangedMarriageBarter_ClanRelatives_CompletesMarriageAndPaymentEvenWhenAListenerThrows(
        Romance.RomanceLevelEnum initialLevel, Interruption interrupt)
    {
        const int initialPlayerGold = 1_000_000;
        const int initialCounterpartyGold = 75;
        const int offeredGold = 500_000;

        var client = Clients.First();
        var player = CreatePartyWithRegisteredLeader();
        var counterparty = CreatePartyWithRegisteredLeader();
        var playerRelativeId = TestEnvironment.CreateRegisteredObject<Hero>();
        var counterpartyRelativeId = TestEnvironment.CreateRegisteredObject<Hero>();

        RegisterPlayer(client, player.HeroId, player.MobilePartyId);
        SetMainHero(player.HeroId);

        Server.Call(() =>
        {
            new GoldBarterBehavior().RegisterEvents();

            Assert.True(Server.ObjectManager.TryGetObject<Hero>(player.HeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(counterparty.HeroId, out var counterpartyHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerRelativeId, out var playerRelative));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(counterpartyRelativeId, out var counterpartyRelative));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(counterparty.MobilePartyId, out var counterpartyParty));

            playerRelative.SetBirthDay(CampaignTime.YearsFromNow(-28f));
            counterpartyRelative.SetBirthDay(CampaignTime.YearsFromNow(-24f));
            playerRelative.Occupation = Occupation.Lord;
            counterpartyRelative.Occupation = Occupation.Lord;
            playerRelative.IsFemale = false;
            counterpartyRelative.IsFemale = true;
            playerRelative.Clan = playerHero.Clan;
            counterpartyRelative.Clan = counterpartyHero.Clan;
            playerHero.Gold = initialPlayerGold;
            counterpartyHero.Gold = initialCounterpartyGold;

            Assert.True(Campaign.Current.Models.MarriageModel.IsCoupleSuitableForMarriage(
                playerRelative,
                counterpartyRelative));
            Assert.True(ConversationPartyHold.TryEngage(
                Server.Resolve<ConversationPartyTracker>(),
                client.NetPeer,
                player.PartyId,
                counterpartyParty,
                counterparty.PartyId,
                engagerIsDefender: true));
        });
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerRelativeId, out var playerRelative));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(counterpartyRelativeId, out var counterpartyRelative));
            Romance.SetRomanticState(
                playerRelative,
                counterpartyRelative,
                initialLevel);
            Assert.False(BarterManager.Instance.LastBarterIsAccepted);
        });
        Server.NetworkSentMessages.Clear();

        var requestId = Guid.NewGuid().ToString("N");
        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkAuthorizeMarriageBarter(
            requestId,
            counterparty.HeroId,
            MarriageConversationContext.MapParty,
            counterparty.PartyId,
            playerRelativeId,
            counterpartyRelativeId)));

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(playerRelativeId, out var playerRelative));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(counterpartyRelativeId, out var counterpartyRelative));
            Assert.Equal(Romance.RomanceLevelEnum.MatchMadeByFamily,
                Romance.GetRomanticLevel(playerRelative, counterpartyRelative));
        });
        TestEnvironment.FlushCoalescer();
        foreach (var environmentClient in Clients)
        {
            environmentClient.Call(() =>
            {
                Assert.True(environmentClient.ObjectManager.TryGetObject<Hero>(playerRelativeId, out var playerRelative));
                Assert.True(environmentClient.ObjectManager.TryGetObject<Hero>(counterpartyRelativeId, out var counterpartyRelative));
                Assert.Equal(Romance.RomanceLevelEnum.MatchMadeByFamily,
                    Romance.GetRomanticLevel(playerRelative, counterpartyRelative));
            });
        }

        var terms = new List<MarriageBarterTerm>
        {
            new MarriageBarterTerm(MarriageBarterTermType.Gold, player.HeroId, null, null, true, offeredGold),
        };
        var interruptions = 0;
        string? itemId = interrupt == Interruption.AfterGoldTransfer ? TestEnvironment.CreateRegisteredObject<ItemObject>() : null;
        Server.Call(() =>
        {
            if (interrupt == Interruption.BeforeClanChange)
            {
                CampaignEvents.BeforeHeroesMarried.AddNonSerializedListener(this, (first, second, _) =>
                {
                    if (first.Spouse == second && second.Spouse == first && first.Clan != second.Clan &&
                        Romance.GetRomanticLevel(first, second) == Romance.RomanceLevelEnum.MatchMadeByFamily)
                        interruptions++;
                    throw new InvalidOperationException("Interrupted after setting the spouses.");
                });
            }
            else if (interrupt == Interruption.AfterRomanceChange)
            {
                CampaignEvents.RomanticStateChanged.AddNonSerializedListener(this, (_, _, level) =>
                {
                    if (level != Romance.RomanceLevelEnum.Marriage) return;
                    interruptions++;
                    throw new InvalidOperationException("Interrupted before the romance snapshot.");
                });
            }
            else if (itemId != null)
            {
                // Supply a priced item after the gold, without needing the campaign's settlement price cache.
                var item = Server.GetRegisteredObject<ItemObject>(itemId);
                Server.GetRegisteredObject<MobileParty>(player.MobilePartyId).ItemRoster.AddToCounts(item, 2);
                CampaignEvents.BarterablesRequested.AddNonSerializedListener(this, data =>
                    data.AddBarterable<ItemBarterGroup>(new ItemBarterable(data.OffererHero, data.OtherHero,
                        data.OffererParty, data.OtherParty, new ItemRosterElement(item, 2), 200)));
                terms.Add(new MarriageBarterTerm(MarriageBarterTermType.Item, player.HeroId, itemId, null, true, 1));
                CampaignEvents.HeroOrPartyTradedGold.AddNonSerializedListener(this, (_, _, _, _) =>
                {
                    interruptions++;
                    throw new InvalidOperationException("Interrupted after paying gold.");
                });
            }
        });

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestMarriageBarter(
            counterparty.HeroId,
            MarriageConversationContext.MapParty,
            counterparty.PartyId,
            playerRelativeId,
            counterpartyRelativeId,
            terms.ToArray(),
            requestId)));
        TestEnvironment.FlushCoalescer();

        Assert.Equal(interrupt == Interruption.None ? 0 : 1, interruptions);
        var result = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkMarriageBarterResult>());
        Assert.True(result.Accepted, result.Reason);
        Assert.Equal(requestId, result.RequestId);
        Assert.Equal(initialPlayerGold - offeredGold, result.PlayerGold);
        Server.Call(() => Assert.False(BarterManager.Instance.LastBarterIsAccepted));

        foreach (var instance in Clients.Prepend(Server))
        {
            AssertArrangedMarriageAndGold(
                instance,
                player.HeroId,
                playerRelativeId,
                counterpartyRelativeId,
                counterparty.HeroId,
                initialPlayerGold - offeredGold,
                initialCounterpartyGold + offeredGold);
            if (itemId != null)
            {
                instance.Call(() =>
                {
                    var item = instance.GetRegisteredObject<ItemObject>(itemId);
                    Assert.Equal(1, instance.GetRegisteredObject<MobileParty>(player.MobilePartyId).ItemRoster.GetItemNumber(item));
                    Assert.Equal(1, instance.GetRegisteredObject<MobileParty>(counterparty.MobilePartyId).ItemRoster.GetItemNumber(item));
                });
            }
        }

        Server.Call(() => ConversationPartyHold.EndEngagement(
            Server.Resolve<ConversationPartyTracker>(),
            client.NetPeer));
        Server.PumpGameThread();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RepairMarriage_RemovesTheOldRoleAndFinishesTheMarriageOnEveryPeer(bool governor)
    {
        var player = CreatePartyWithRegisteredLeader();
        var oldParty = CreatePartyWithRegisteredLeader();
        var removals = 0;
        var spouseId = TestEnvironment.CreateRegisteredObject<Hero>();
        var townId = TestEnvironment.CreateRegisteredObject<Town>();
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        RegisterPlayer(Clients.First(), player.HeroId, player.MobilePartyId);
        SetMainHero(player.HeroId);

        Server.Call(() =>
        {
            var hero = Server.GetRegisteredObject<Hero>(player.HeroId);
            var spouse = Server.GetRegisteredObject<Hero>(spouseId);
            var party = Server.GetRegisteredObject<MobileParty>(oldParty.MobilePartyId);
            spouse.Clan = party.ActualClan;
            spouse.IsFemale = !hero.IsFemale;
            spouse.Occupation = Occupation.Lord;
            if (governor)
            {
                var town = Server.GetRegisteredObject<Town>(townId);
                var settlement = Server.GetRegisteredObject<Settlement>(settlementId);
                settlement.Town = town;
                town.Owner = settlement.Party;
                town._ownerClan = spouse.Clan;
                spouse.StayingInSettlement = settlement;
                town.Governor = spouse;
                CampaignEvents.OnGovernorChangedEvent.AddNonSerializedListener(this, (_, previous, _) =>
                {
                    if (previous != spouse) return;
                    removals++;
                    throw new InvalidOperationException("Interrupted after removing the governor.");
                });
            }
            else
            {
                party.MemberRoster.AddToCounts(spouse.CharacterObject, 1);
            }

            hero.Spouse = spouse;
            ChangeRomanticStateAction.Apply(hero, spouse, Romance.RomanceLevelEnum.MatchMadeByFamily);
        });
        TestEnvironment.FlushCoalescer();
        CheckPeers(false);

        Server.Call(() =>
        {
            var commands = Server.Resolve<ICoopCommandRegistry>();
            var args = new CoopCommandArgsFactory().FromValues(new[] { spouseId, player.HeroId });
            const string command = "coop.debug.romance.repair_marriage";
            var result = commands.ProcessCommand(command, args);
            Assert.True(result.Succeeded, result.Output);
            Assert.Contains("MatchMadeByFamily", result.Output);
            Assert.Contains("romance=Marriage", result.Output);
            var repeated = commands.ProcessCommand(command, args);
            Assert.False(repeated.Succeeded);
            Assert.Contains("already complete", repeated.Output);
        });
        TestEnvironment.FlushCoalescer();
        CheckPeers(true);
        Assert.Equal(governor ? 1 : 0, removals);

        void CheckPeers(bool repaired)
        {
            foreach (var instance in Clients.Prepend(Server))
            {
                instance.Call(() =>
                {
                    var hero = instance.GetRegisteredObject<Hero>(player.HeroId);
                    var spouse = instance.GetRegisteredObject<Hero>(spouseId);
                    var party = instance.GetRegisteredObject<MobileParty>(oldParty.MobilePartyId);
                    Assert.Same(hero, spouse.Spouse);
                    Assert.Same(spouse, hero.Spouse);
                    Assert.Same(instance.GetRegisteredObject<MobileParty>(player.MobilePartyId), hero.PartyBelongedTo);
                    Assert.NotSame(hero.Clan, party.ActualClan);
                    Assert.Same(repaired ? hero.Clan : party.ActualClan, spouse.Clan);
                    Assert.Equal(repaired ? Romance.RomanceLevelEnum.Marriage : Romance.RomanceLevelEnum.MatchMadeByFamily,
                        Romance.GetRomanticLevel(hero, spouse));
                    if (governor)
                    {
                        var town = instance.GetRegisteredObject<Town>(townId);
                        Assert.Same(repaired ? null : spouse, town.Governor);
                        Assert.Same(repaired ? null : town, spouse.GovernorOf);
                    }
                    else
                    {
                        Assert.Same(repaired ? null : party, spouse.PartyBelongedTo);
                        Assert.Equal(repaired ? 0 : 1, party.MemberRoster.GetTroopCount(spouse.CharacterObject));
                    }
                });
            }
        }
    }

    [Fact]
    public void MarriageBarter_DifferentActiveConversation_RejectsWithoutEffects()
    {
        const int initialPlayerGold = 1_000;
        const int initialCounterpartyGold = 25;

        var client = Clients.First();
        var player = CreatePartyWithRegisteredLeader();
        var activeCounterparty = CreatePartyWithRegisteredLeader();
        var requestedCounterparty = CreatePartyWithRegisteredLeader();
        var proposedSpouseId = TestEnvironment.CreateRegisteredObject<Hero>();

        RegisterPlayer(client, player.HeroId, player.MobilePartyId);
        SetMainHero(player.HeroId);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(player.HeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(requestedCounterparty.HeroId, out var requestedHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(activeCounterparty.MobilePartyId, out var activeParty));
            playerHero.Gold = initialPlayerGold;
            requestedHero.Gold = initialCounterpartyGold;

            Assert.True(ConversationPartyHold.TryEngage(
                Server.Resolve<ConversationPartyTracker>(),
                client.NetPeer,
                player.PartyId,
                activeParty,
                activeCounterparty.PartyId,
                engagerIsDefender: true));
        });
        TestEnvironment.FlushCoalescer();
        Server.NetworkSentMessages.Clear();

        var requestId = Guid.NewGuid().ToString("N");
        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkAuthorizeMarriageBarter(
            requestId,
            requestedCounterparty.HeroId,
            MarriageConversationContext.MapParty,
            requestedCounterparty.PartyId,
            player.HeroId,
            proposedSpouseId)));

        Server.Call(() => ConversationPartyHold.EndEngagement(
            Server.Resolve<ConversationPartyTracker>(),
            client.NetPeer));

        client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestMarriageBarter(
            requestedCounterparty.HeroId,
            MarriageConversationContext.MapParty,
            requestedCounterparty.PartyId,
            player.HeroId,
            proposedSpouseId,
            new[]
            {
                new MarriageBarterTerm(
                    MarriageBarterTermType.Gold,
                    player.HeroId,
                    objectId: null,
                    itemModifierId: null,
                    itemModifierNull: true,
                    amount: 500),
            },
            requestId)));

        var result = Server.NetworkSentMessages.GetMessages<NetworkMarriageBarterResult>().Single();
        Assert.False(result.Accepted);
        Assert.Equal(requestId, result.RequestId);
        Assert.Equal(initialPlayerGold, result.PlayerGold);
        Assert.Contains("authorized", result.Reason, StringComparison.OrdinalIgnoreCase);

        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<Hero>(player.HeroId, out var playerHero));
                Assert.True(instance.ObjectManager.TryGetObject<Hero>(requestedCounterparty.HeroId, out var requestedHero));
                Assert.True(instance.ObjectManager.TryGetObject<Hero>(proposedSpouseId, out var proposedSpouse));
                Assert.Equal(initialPlayerGold, playerHero.Gold);
                Assert.Equal(initialCounterpartyGold, requestedHero.Gold);
                Assert.Null(playerHero.Spouse);
                Assert.Null(proposedSpouse.Spouse);
            });
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MarriageBarter_LeaderHoldCoversArmyMemberOnlyWhileAttached(bool memberStaysAttached)
    {
        const int initialPlayerGold = 1_000_000;
        const int offeredGold = 500_000;

        var client = Clients.First();
        var player = CreatePartyWithRegisteredLeader();
        var leader = CreatePartyWithRegisteredLeader();
        var member = CreatePartyWithRegisteredLeader();
        var spouseId = TestEnvironment.CreateRegisteredObject<Hero>();
        var tracker = Server.Resolve<ConversationPartyTracker>();

        RegisterPlayer(client, player.HeroId, player.MobilePartyId);
        SetMainHero(player.HeroId);
        Server.Call(() =>
        {
            new GoldBarterBehavior().RegisterEvents();

            Assert.True(Server.ObjectManager.TryGetObject<Hero>(player.HeroId, out var playerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(member.HeroId, out var memberHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(spouseId, out var spouse));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(leader.MobilePartyId, out var leaderParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(member.MobilePartyId, out var memberParty));
            playerHero.SetBirthDay(CampaignTime.YearsFromNow(-30f));
            spouse.SetBirthDay(CampaignTime.YearsFromNow(-25f));
            playerHero.Occupation = Occupation.Lord;
            spouse.Occupation = Occupation.Lord;
            spouse.IsFemale = !playerHero.IsFemale;
            spouse.Clan = memberHero.Clan;
            playerHero.Gold = initialPlayerGold;
            memberParty.Army = new Army(GameObjectCreator.CreateInitializedObject<Kingdom>(), leaderParty, Army.ArmyTypes.Patrolling);
            memberParty.AttachedTo = leaderParty;
            Romance.SetRomanticState(playerHero, spouse, Romance.RomanceLevelEnum.CoupleAgreedOnMarriage);
            Assert.True(ConversationPartyHold.TryEngage(
                tracker, client.NetPeer, player.PartyId, leaderParty, leader.PartyId, engagerIsDefender: false));
        });
        Server.NetworkSentMessages.Clear();

        try
        {
            var requestId = Guid.NewGuid().ToString("N");
            client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkAuthorizeMarriageBarter(
                requestId,
                member.HeroId,
                MarriageConversationContext.MapParty,
                member.PartyId,
                spouseId,
                player.HeroId)));

            if (!memberStaysAttached)
            {
                Server.Call(() =>
                {
                    Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(member.MobilePartyId, out var memberParty));
                    memberParty.AttachedTo = null;
                });
            }

            client.Call(() => client.Resolve<INetwork>().SendAll(new NetworkRequestMarriageBarter(
                member.HeroId,
                MarriageConversationContext.MapParty,
                member.PartyId,
                spouseId,
                player.HeroId,
                new[]
                {
                    new MarriageBarterTerm(
                        MarriageBarterTermType.Gold,
                        player.HeroId,
                        objectId: null,
                        itemModifierId: null,
                        itemModifierNull: true,
                        amount: offeredGold),
                },
                requestId)));
            TestEnvironment.FlushCoalescer();

            var result = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkMarriageBarterResult>());
            Assert.Equal(memberStaysAttached, result.Accepted);
            if (memberStaysAttached)
            {
                Assert.Null(result.Reason);
            }
            else
            {
                Assert.Equal("The marriage conversation is no longer active.", result.Reason);
                Server.Call(() =>
                {
                    Assert.True(Server.ObjectManager.TryGetObject<Hero>(player.HeroId, out var playerHero));
                    Assert.True(Server.ObjectManager.TryGetObject<Hero>(spouseId, out var spouse));
                    Assert.Null(playerHero.Spouse);
                    Assert.Null(spouse.Spouse);
                    Assert.Equal(initialPlayerGold, playerHero.Gold);
                });
            }
        }
        finally
        {
            Server.Call(() => ConversationPartyHold.EndEngagement(tracker, client.NetPeer));
        }

        Server.PumpGameThread();
    }

    private (string HeroId, string MobilePartyId, string PartyId) CreatePartyWithRegisteredLeader()
    {
        var mobilePartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        string? heroId = null;
        string? partyId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var party));
            Assert.NotNull(party.LeaderHero);
            Assert.True(Server.ObjectManager.TryGetId(party.LeaderHero, out heroId));
            Assert.True(Server.ObjectManager.TryGetId(party.Party, out partyId));
        });

        Assert.NotNull(heroId);
        Assert.NotNull(partyId);
        return (heroId!, mobilePartyId, partyId!);
    }

    private void RegisterPlayer(EnvironmentInstance client, string heroId, string mobilePartyId)
    {
        const string controllerId = "PlayerOne";
        client.Resolve<IControllerIdProvider>().SetControllerId(controllerId);
        RegisterAsPlayerParty(controllerId, heroId, mobilePartyId);
        Server.Resolve<IPlayerManager>().BindRegisteredPeer(controllerId, client.NetPeer);
    }

    private void SetMainHero(string heroId)
    {
        void Set(EnvironmentInstance instance)
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<Hero>(heroId, out var hero));
                Game.Current.PlayerTroop = hero.CharacterObject;
                Assert.Same(hero, Hero.MainHero);
            });
        }

        Set(Server);
        foreach (var client in Clients)
            Set(client);
    }

    private static void AssertMarriageAndGold(
        EnvironmentInstance instance,
        string playerHeroId,
        string spouseId,
        string counterpartyHeroId,
        int expectedPlayerGold,
        int expectedCounterpartyGold,
        bool assertMainHero)
    {
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(instance.ObjectManager.TryGetObject<Hero>(spouseId, out var spouse));
            Assert.True(instance.ObjectManager.TryGetObject<Hero>(counterpartyHeroId, out var counterpartyHero));
            Assert.Same(spouse, playerHero.Spouse);
            Assert.Same(playerHero, spouse.Spouse);
            Assert.Equal(expectedPlayerGold, playerHero.Gold);
            Assert.Equal(expectedCounterpartyGold, counterpartyHero.Gold);
            if (assertMainHero)
            {
                Assert.Same(playerHero, Hero.MainHero);
                Assert.Equal(expectedPlayerGold, Hero.MainHero.Gold);
            }
        });
    }

    private static void AssertArrangedMarriageAndGold(
        EnvironmentInstance instance,
        string playerHeroId,
        string playerRelativeId,
        string counterpartyRelativeId,
        string counterpartyHeroId,
        int expectedPlayerGold,
        int expectedCounterpartyGold)
    {
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<Hero>(playerHeroId, out var playerHero));
            Assert.True(instance.ObjectManager.TryGetObject<Hero>(playerRelativeId, out var playerRelative));
            Assert.True(instance.ObjectManager.TryGetObject<Hero>(counterpartyRelativeId, out var counterpartyRelative));
            Assert.True(instance.ObjectManager.TryGetObject<Hero>(counterpartyHeroId, out var counterpartyHero));
            Assert.Same(counterpartyRelative, playerRelative.Spouse);
            Assert.Same(playerRelative, counterpartyRelative.Spouse);
            Assert.Same(playerHero.Clan, playerRelative.Clan);
            Assert.Same(playerHero.Clan, counterpartyRelative.Clan);
            Assert.Equal(Romance.RomanceLevelEnum.Marriage, Romance.GetRomanticLevel(playerRelative, counterpartyRelative));
            Assert.Same(playerHero, Hero.MainHero);
            Assert.Equal(expectedPlayerGold, playerHero.Gold);
            Assert.Equal(expectedCounterpartyGold, counterpartyHero.Gold);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InterruptedPartyLeaderRemoval_FinishesMarriageAndStartsDisbandOnEveryPeer(bool repair)
    {
        var staying = CreatePartyWithRegisteredLeader();
        var departing = CreatePartyWithRegisteredLeader();
        var clanLeaderId = TestEnvironment.CreateRegisteredObject<Hero>();
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var interrupted = false;

        // The test bootstrap writes the state field directly, bypassing the fugitive state broadcast.
        using var nativeState = new NativeHeroStateScope();
        Server.Call(() =>
        {
            var disband = new DisbandPartyCampaignBehavior();
            Campaign.Current.AddCampaignBehaviorManager(new CampaignBehaviorManager(new CampaignBehaviorBase[] { disband }));
            disband.RegisterEvents();
            var hero = Server.GetRegisteredObject<Hero>(staying.HeroId);
            var spouse = Server.GetRegisteredObject<Hero>(departing.HeroId);
            var party = Server.GetRegisteredObject<MobileParty>(departing.MobilePartyId);
            var clanLeader = Server.GetRegisteredObject<Hero>(clanLeaderId);
            clanLeader.Clan = spouse.Clan;
            spouse.Clan.SetLeader(clanLeader);
            party.MemberRoster.AddToCounts(Server.GetRegisteredObject<CharacterObject>(troopId), 1);
            hero.SetBirthDay(CampaignTime.YearsFromNow(-30f));
            spouse.SetBirthDay(CampaignTime.YearsFromNow(-25f));
            hero.Occupation = spouse.Occupation = Occupation.Lord;
            spouse.IsFemale = !hero.IsFemale;

            CampaignEvents.OnPartyLeaderChangedEvent.AddNonSerializedListener(this, (changed, previous) =>
            {
                if (changed != party || previous != spouse) return;
                interrupted = !party.MemberRoster.Contains(spouse.CharacterObject) &&
                    party.LeaderHero == null && spouse.PartyBelongedTo == party;
                throw new InvalidOperationException("Interrupted while clearing the party leader.");
            });

            if (repair)
            {
                // Interrupt the vanilla transfer directly so the finalizer cannot finish it before the command.
                hero.Spouse = spouse;
                ChangeRomanticStateAction.Apply(hero, spouse, Romance.RomanceLevelEnum.MatchMadeByFamily);
                Assert.Throws<InvalidOperationException>(() =>
                    MarriageAction.HandleClanChangeAfterMarriageForHero(spouse, hero.Clan));
                var args = new CoopCommandArgsFactory().FromValues(new[] { staying.HeroId, departing.HeroId });
                var result = Server.Resolve<ICoopCommandRegistry>().ProcessCommand("coop.debug.romance.repair_marriage", args);
                Assert.True(result.Succeeded, result.Output);
            }
            else
            {
                MarriageAction.Apply(hero, spouse);
            }
            Assert.True(interrupted);
            Assert.True(disband.IsPartyWaitingForDisband(party));
        });
        TestEnvironment.PumpAndFlush();

        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                var hero = instance.GetRegisteredObject<Hero>(staying.HeroId);
                var spouse = instance.GetRegisteredObject<Hero>(departing.HeroId);
                var party = instance.GetRegisteredObject<MobileParty>(departing.MobilePartyId);
                Assert.Same(hero, spouse.Spouse);
                Assert.Same(spouse, hero.Spouse);
                Assert.Same(hero.Clan, spouse.Clan);
                Assert.Equal(Romance.RomanceLevelEnum.Marriage, Romance.GetRomanticLevel(hero, spouse));
                Assert.Equal(Hero.CharacterStates.Fugitive, spouse.HeroState);
                Assert.Null(spouse.PartyBelongedTo);
                Assert.False(party.MemberRoster.Contains(spouse.CharacterObject));
                Assert.Null(party.LeaderHero);
                Assert.False(TaleWorlds.Localization.TextObject.IsNullOrEmpty(party.Party.CustomName));
            });
        }
    }

    [Theory]
    [InlineData("army", "in an army")]
    [InlineData("battle", "in a map event")]
    [InlineData("leader", "Swapping the hero order would move the other clan leader")]
    public void RepairMarriage_UnsafeTransfer_LeavesBothClansAndThePartyAlone(string obstacle, string reason)
    {
        var staying = CreatePartyWithRegisteredLeader();
        var oldParty = CreatePartyWithRegisteredLeader();
        var spouseId = obstacle == "leader" ? oldParty.HeroId : TestEnvironment.CreateRegisteredObject<Hero>();
        if (obstacle == "battle") CreateServerMapEvent(attackerId: oldParty.MobilePartyId);

        Server.Call(() =>
        {
            var hero = Server.GetRegisteredObject<Hero>(staying.HeroId);
            var spouse = Server.GetRegisteredObject<Hero>(spouseId);
            var party = Server.GetRegisteredObject<MobileParty>(oldParty.MobilePartyId);
            var leader = party.LeaderHero;
            if (spouse != leader)
            {
                spouse.Clan = leader.Clan;
                party.MemberRoster.AddToCounts(spouse.CharacterObject, 1);
            }
            if (obstacle == "army")
                _ = new Army(GameObjectCreator.CreateInitializedObject<Kingdom>(), party, Army.ArmyTypes.Patrolling);
            var army = party.Army;
            var mapEvent = party.MapEvent;
            var clan = spouse.Clan;
            var destination = hero.Clan;
            hero.Spouse = spouse;
            ChangeRomanticStateAction.Apply(hero, spouse, Romance.RomanceLevelEnum.MatchMadeByFamily);

            var args = new CoopCommandArgsFactory().FromValues(new[] { staying.HeroId, spouseId });
            var result = Server.Resolve<ICoopCommandRegistry>().ProcessCommand("coop.debug.romance.repair_marriage", args);

            Assert.False(result.Succeeded);
            Assert.Contains(reason, result.Output);
            Assert.Same(spouse, hero.Spouse);
            Assert.Same(hero, spouse.Spouse);
            Assert.Equal(Romance.RomanceLevelEnum.MatchMadeByFamily, Romance.GetRomanticLevel(hero, spouse));
            Assert.Same(destination, hero.Clan);
            Assert.Same(clan, spouse.Clan);
            Assert.Same(leader, clan.Leader);
            Assert.Same(leader, party.LeaderHero);
            Assert.Same(party, spouse.PartyBelongedTo);
            Assert.True(party.MemberRoster.Contains(spouse.CharacterObject));
            Assert.Same(army, party.Army);
            Assert.Same(mapEvent, party.MapEvent);
        });
    }
}
