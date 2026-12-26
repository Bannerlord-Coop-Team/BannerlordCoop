using Coop.Api.Messaging;
using Common.Network;
using Common.Util;
using Common.PacketHandlers;
using Common.Serialization;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using GameInterface.Configuration;
using GameInterface.Services.Entity;
using GameInterface.Services.MapEvents.Messages.Conversation;
using GameInterface.Services.MapEvents.PlayerPartyInteractions;
using GameInterface.Services.MobileParties.Extensions;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Villages.Interfaces;
using HarmonyLib;
using LiteNetLib;
using Moq;
using System.Reflection;
using System.Xml;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Map;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Naval;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Siege;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using TaleWorlds.ObjectSystem;
using Xunit.Abstractions;

namespace E2E.Tests.Services.MapEvents;

/// <summary>Shares party, faction, siege, dialog, network and map setup across player party interaction tests.</summary>
public abstract class PlayerPartyInteractionTestBase : MapEventTestBase
{
    protected PlayerPartyInteractionTestBase(ITestOutputHelper output) : base(output)
    {
        ClearPlayerPartyInteractionState();
    }

    private void ClearPlayerPartyInteractionState()
    {
        Server.Call(ClearPlayerPartyInteractionStateForInstance);

        foreach (var client in Clients)
            client.Call(ClearPlayerPartyInteractionStateForInstance);
    }

    private static void ClearPlayerPartyInteractionStateForInstance()
    {
        PlayerPartyInteractionDialogState.Clear();
    }

    protected (EnvironmentInstance client1, EnvironmentInstance client2, string initiatorPartyId, string responderPartyId) CreateTwoPlayerParties()
    {
        var (client1, client2, _, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerPartiesWithHeroes();
        return (client1, client2, initiatorPartyId, responderPartyId);
    }

    // The two traders of a player-party interaction test and their heroes and parties.
    protected sealed record TwoPlayerParties(
        EnvironmentInstance Client1,
        EnvironmentInstance Client2,
        string InitiatorHeroId,
        string ResponderHeroId,
        string InitiatorPartyId,
        string ResponderPartyId);

    protected TwoPlayerParties CreateTwoPlayerPartiesWithHeroes()
    {
        var clients = Clients.ToArray();
        var client1 = clients[0];
        var client2 = clients[1];

        client1.Resolve<IControllerIdProvider>().SetControllerId("PlayerOne");
        client2.Resolve<IControllerIdProvider>().SetControllerId("PlayerTwo");

        var (initiatorHeroId, initiatorMobilePartyId) = CreatePlayerHeroParty("PlayerOne");
        var (responderHeroId, responderMobilePartyId) = CreatePlayerHeroParty("PlayerTwo");
        Server.Call(() =>
        {
            var playerManager = Server.Resolve<IPlayerManager>();
            playerManager.BindRegisteredPeer("PlayerOne", client1.NetPeer);
            playerManager.BindRegisteredPeer("PlayerTwo", client2.NetPeer);
        });

        return new TwoPlayerParties(
            client1,
            client2,
            initiatorHeroId,
            responderHeroId,
            GetPartyBaseId(Server, initiatorMobilePartyId),
            GetPartyBaseId(Server, responderMobilePartyId));
    }

    protected (string heroId, string mobilePartyId, string partyId) CreateAiPartyWithRegisteredLeader()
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

    protected void SetMainParty(EnvironmentInstance instance, string partyId)
    {
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(partyId, out var party));
            Assert.NotNull(party.MobileParty);
            Campaign.Current.MainParty = party.MobileParty;
        }, MapEventDisabledMethods);
    }

    protected void PreparePlayerPartyForCapture(string heroId, string partyId)
    {
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(heroId, out var hero));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(partyId, out var party));

            using (new AllowedThread())
            {
                party.MobileParty.MemberRoster.AddToCounts(hero.CharacterObject, 1);
                hero.PartyBelongedTo = party.MobileParty;
                party.MobileParty.ChangePartyLeader(hero);
            }
        });
    }

    protected static string GetMobilePartyId(EnvironmentInstance instance, string partyId)
    {
        string? mobilePartyId = null;

        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(partyId, out var party));
            Assert.NotNull(party.MobileParty);
            Assert.True(instance.ObjectManager.TryGetId(party.MobileParty, out mobilePartyId));
        });

        Assert.NotNull(mobilePartyId);
        return mobilePartyId!;
    }

    protected static string GetPartyBaseId(EnvironmentInstance instance, string mobilePartyId)
    {
        string? partyBaseId = null;

        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(mobilePartyId, out var party));
            Assert.True(instance.ObjectManager.TryGetId(party.Party, out partyBaseId));
        });

        Assert.NotNull(partyBaseId);
        return partyBaseId!;
    }

    protected (string initiatorClanId, string responderClanId) AssignDistinctClans(string initiatorPartyId, string responderPartyId)
    {
        var initiatorClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var responderClanId = TestEnvironment.CreateRegisteredObject<Clan>();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(Server.ObjectManager.TryGetObject<Clan>(initiatorClanId, out var initiatorClan));
            Assert.True(Server.ObjectManager.TryGetObject<Clan>(responderClanId, out var responderClan));

            initiatorParty.LeaderHero.Clan = initiatorClan;
            responderParty.LeaderHero.Clan = responderClan;
            initiatorParty.MobileParty.ActualClan = initiatorClan;
            responderParty.MobileParty.ActualClan = responderClan;
            Assert.Equal(initiatorClan, initiatorParty.MapFaction);
            Assert.Equal(responderClan, responderParty.MapFaction);
        });

        return (initiatorClanId, responderClanId);
    }

    protected string AssignSameClan(string initiatorPartyId, string responderPartyId)
    {
        var clanId = TestEnvironment.CreateRegisteredObject<Clan>();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(Server.ObjectManager.TryGetObject<Clan>(clanId, out var clan));

            initiatorParty.LeaderHero.Clan = clan;
            responderParty.LeaderHero.Clan = clan;
            initiatorParty.MobileParty.ActualClan = clan;
            responderParty.MobileParty.ActualClan = clan;
            Assert.Equal(clan, initiatorParty.MapFaction);
            Assert.Equal(clan, responderParty.MapFaction);
        });

        return clanId;
    }

    protected (string initiatorClanId, string responderClanId) MakePartiesHostile(string initiatorPartyId, string responderPartyId)
    {
        var initiatorClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var responderClanId = TestEnvironment.CreateRegisteredObject<Clan>();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(Server.ObjectManager.TryGetObject<Clan>(initiatorClanId, out var initiatorClan));
            Assert.True(Server.ObjectManager.TryGetObject<Clan>(responderClanId, out var responderClan));

            initiatorParty.LeaderHero.Clan = initiatorClan;
            responderParty.LeaderHero.Clan = responderClan;
            initiatorClan.SetLeader(initiatorParty.LeaderHero);
            responderClan.SetLeader(responderParty.LeaderHero);
            initiatorParty.MobileParty.ActualClan = initiatorClan;
            responderParty.MobileParty.ActualClan = responderClan;
            VillageHostileFactionStanceHelper.ApplyWarStance(initiatorClan, responderClan);
            Assert.Equal(initiatorClan, initiatorParty.MapFaction);
            Assert.Equal(responderClan, responderParty.MapFaction);
            Assert.Contains(responderClan, initiatorClan.FactionsAtWarWith);
            Assert.Contains(initiatorClan, responderClan.FactionsAtWarWith);
        });

        return (initiatorClanId, responderClanId);
    }

    protected (string initiatorClanId, string responderClanId, string responderFactionId) AssignClanLeaders(
        string initiatorPartyId, string responderPartyId, bool responderRulesKingdom)
    {
        var (initiatorClanId, responderClanId) = AssignDistinctClans(initiatorPartyId, responderPartyId);
        var responderFactionId = responderRulesKingdom ? TestEnvironment.CreateRegisteredObject<Kingdom>() : responderClanId;
        Server.Call(() =>
        {
            var initiator = Server.GetRegisteredObject<PartyBase>(initiatorPartyId);
            var responder = Server.GetRegisteredObject<PartyBase>(responderPartyId);

            // Stance keys order the two factions by id. The fixture creates both with id zero.
            initiator.LeaderHero.Clan.Id = new MBGUID(1);
            initiator.LeaderHero.Clan.SetLeader(initiator.LeaderHero);
            responder.LeaderHero.Clan.SetLeader(responder.LeaderHero);
            if (responderRulesKingdom)
            {
                var kingdom = Server.GetRegisteredObject<Kingdom>(responderFactionId);
                responder.LeaderHero.Clan.Kingdom = kingdom;
                kingdom.RulingClan = responder.LeaderHero.Clan;
            }
        });

        return (initiatorClanId, responderClanId, responderFactionId);
    }

    private static string GetFactionDebugName(EnvironmentInstance instance, IFaction faction)
    {
        if (instance.ObjectManager.TryGetId(faction, out var factionId))
            return $"{faction.GetType().Name}:{factionId}";

        return faction.GetType().Name;
    }

    protected static bool TryGetFaction(EnvironmentInstance instance, string factionId, out IFaction? faction)
    {
        if (instance.ObjectManager.TryGetObject<Kingdom>(factionId, out var kingdom))
        {
            faction = kingdom;
            return true;
        }

        if (instance.ObjectManager.TryGetObject<Clan>(factionId, out var clan))
        {
            faction = clan;
            return true;
        }

        faction = null;
        return false;
    }

    protected static void SetupFief(Settlement settlement, Town town, PartyBase ownerParty)
    {
        settlement.Town = town;
        settlement.SetSettlementComponent(town);
        town.OwnerClan = ownerParty.LeaderHero.Clan;
        town.IsOwnerUnassigned = false;
    }

    protected (string SiegeEventId, string SettlementId, string LeaderPartyId) CreateSyncedSiege(
        string? leaderMobilePartyId = null)
    {
        var siegeCreationDisabledMethods = new[]
        {
            AccessTools.Method(typeof(MobileParty), nameof(MobileParty.OnPartyJoinedSiegeInternal)),
            AccessTools.Method(typeof(BesiegerCamp), nameof(BesiegerCamp.InitializeSiegeEventSide)),
            AccessTools.Method(typeof(Settlement), nameof(Settlement.InitializeSiegeEventSide)),
        };
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        leaderMobilePartyId ??= TestEnvironment.CreateRegisteredObject<MobileParty>();
        var leaderPartyId = GetPartyBaseId(Server, leaderMobilePartyId);

        string? siegeEventId = null;
        string? campId = null;
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(leaderMobilePartyId, out var leader));

            var siegeEvent = new SiegeEvent(settlement, leader);
            Assert.NotNull(siegeEvent.BesiegerCamp);

            Assert.True(Server.ObjectManager.TryGetId(siegeEvent, out siegeEventId));
            Assert.True(Server.ObjectManager.TryGetId(siegeEvent.BesiegerCamp, out campId));
        }, siegeCreationDisabledMethods);

        Assert.NotNull(siegeEventId);
        Assert.NotNull(campId);

        // The headless fixture suppresses OnPartyJoinedSiegeInternal, so wire the already-synced graph's
        // membership on each replica without replacing any registered siege object.
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<SiegeEvent>(siegeEventId!, out var siegeEvent));
                Assert.True(instance.ObjectManager.TryGetObject<BesiegerCamp>(campId!, out var camp));
                Assert.True(instance.ObjectManager.TryGetObject<Settlement>(settlementId, out var settlement));
                Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(leaderPartyId, out var leaderParty));
                Assert.NotNull(leaderParty.MobileParty);

                using (new AllowedThread())
                {
                    leaderParty.MobileParty._besiegerCamp = camp;
                    camp._leaderParty = leaderParty.MobileParty;
                    if (!camp._besiegerParties.Contains(leaderParty.MobileParty))
                        camp._besiegerParties.Add(leaderParty.MobileParty);
                }

                Assert.Same(camp, siegeEvent.BesiegerCamp);
                Assert.Same(settlement, siegeEvent.BesiegedSettlement);
                Assert.Same(siegeEvent, camp.SiegeEvent);
                Assert.Same(leaderParty.MobileParty, camp.LeaderParty);
            }, MapEventDisabledMethods);
        }

        return (siegeEventId!, settlementId, leaderPartyId);
    }

    protected static bool InvokeEncounterPrefix(string methodName, params object[] arguments)
    {
        var patchType = AccessTools.TypeByName("GameInterface.Services.MapEvents.Patches.EncounterManagerPatches");
        var prefix = AccessTools.Method(patchType, methodName);
        Assert.NotNull(prefix);

        return (bool)prefix.Invoke(null, arguments)!;
    }

    protected void RequestInteraction(
        EnvironmentInstance client,
        string initiatorPartyId,
        string responderPartyId,
        IReadOnlyList<MethodBase>? disabledMethods = null)
    {
        client.Call(() =>
            client.Resolve<INetwork>().SendAll(new NetworkRequestConversation(
                responderPartyId,
                initiatorPartyId,
                forcePlayerOutFromSettlement: false,
                ConversationRestartSource.PlayerEncounter,
                false,
                requestId: "e2e-conversation-request")),
            disabledMethods);
    }

    private protected void DeliverConversationApproval(
        EnvironmentInstance client,
        string playerPartyId,
        string targetPartyId,
        string requestId,
        ConversationRestartSource source,
        bool forcePlayerOutFromSettlement,
        params MethodBase[] additionalDisabledMethods)
    {
        var disabledMethods = MapEventDisabledMethods
            .Concat(additionalDisabledMethods)
            .ToList();

        client.Call(() =>
            client.SimulateMessage(Server.NetPeer, new NetworkAllowConversation(
                targetPartyId,
                playerPartyId,
                forcePlayerOutFromSettlement,
                source,
                requestId)),
            disabledMethods);
    }

    protected void SubmitOption(
        EnvironmentInstance client,
        string sessionId,
        string partyId,
        PlayerPartyInteractionOption option,
        IReadOnlyList<MethodBase>? disabledMethods = null)
    {
        client.Call(() =>
            client.Resolve<INetwork>().SendAll(new NetworkSubmitPlayerPartyInteractionOption(sessionId, option, partyId)),
            disabledMethods);
    }

    private protected void SubmitDialogOption(
        EnvironmentInstance client,
        NetworkPlayerPartyInteractionState state,
        PlayerPartyInteractionOption option)
    {
        client.Call(() =>
        {
            PlayerPartyInteractionDialogState.Apply(state);
            PlayerPartyInteractionDialogState.Submit(option);
        });
    }

    private protected void OpenServiceOptions(
        EnvironmentInstance client,
        NetworkPlayerPartyInteractionState state)
    {
        client.Call(() =>
        {
            PlayerPartyInteractionDialogState.Apply(state);
            PlayerPartyInteractionDialogState.ShowServiceOptions();
        });
    }

    protected sealed class ReliableMessageDeliveryBlocker<TMessage> : IDisposable
        where TMessage : IMessage
    {
        private static readonly MethodInfo DeliveryMethod = AccessTools.Method(
            typeof(TestNetworkRouter),
            nameof(TestNetworkRouter.SendReliablePayload),
            new[] { typeof(NetPeer), typeof(NetPeer), typeof(byte[]) });

        private readonly Harmony harmony = new($"reliable-message-blocker-{typeof(TMessage).Name}-{Guid.NewGuid()}");

        public ReliableMessageDeliveryBlocker()
        {
            harmony.Patch(
                DeliveryMethod,
                prefix: new HarmonyMethod(typeof(ReliableMessageDeliveryBlocker<TMessage>), nameof(AllowDelivery)));
        }

        public void Dispose()
        {
            harmony.Unpatch(DeliveryMethod, HarmonyPatchType.Prefix, harmony.Id);
        }

        private static bool AllowDelivery(ref byte[] payload)
        {
            if (!GameInterface.ContainerProvider.TryResolve<ICommonSerializer>(out var serializer))
                return true;

            object received = serializer.Deserialize(payload);
            if (received is IMessage message)
                return message is not TMessage;
            if (received is not AggregateMessagePacket aggregate || aggregate.Messages == null)
                return true;

            byte[][] deliverable = aggregate.Messages
                .Where(inner => serializer.Deserialize<IMessage>(inner) is not TMessage)
                .ToArray();
            if (deliverable.Length == 0)
                return false;

            payload = deliverable.Length == 1
                ? deliverable[0]
                : serializer.Serialize(new AggregateMessagePacket(deliverable));
            return true;
        }
    }

    protected static MethodBase GetNetworkRoutingMethod()
    {
        var method = AccessTools.Method(
            typeof(TestNetworkRouter),
            nameof(TestNetworkRouter.SendReliablePayload),
            new[] { typeof(NetPeer), typeof(NetPeer), typeof(byte[]) });
        Assert.NotNull(method);
        return method;
    }

    protected static void AssertInteractionStateCleared(EnvironmentInstance client)
    {
        client.Call(() =>
        {
            Assert.False(PlayerPartyInteractionDialogState.HasActiveState);
            Assert.False(client.Resolve<IPlayerPartyTradeContext>().IsActive);
        });
    }

    protected void AssertWarDeclared(EnvironmentInstance instance, string initiatorFactionId, string responderFactionId)
    {
        instance.Call(() =>
        {
            Assert.True(TryGetFaction(instance, initiatorFactionId, out var initiatorFaction));
            Assert.True(TryGetFaction(instance, responderFactionId, out var responderFaction));
            var initiatorMapFaction = initiatorFaction!.MapFaction;
            var responderMapFaction = responderFaction!.MapFaction;
            Assert.NotNull(initiatorMapFaction);
            Assert.NotNull(responderMapFaction);
            Assert.True(
                VillageHostileFactionStanceHelper.HasWarStance(initiatorMapFaction, responderMapFaction),
                $"Expected {GetFactionDebugName(instance, initiatorMapFaction)} to be at war with {GetFactionDebugName(instance, responderMapFaction)}. InitiatorWarsContainsResponder={initiatorMapFaction.FactionsAtWarWith?.Contains(responderMapFaction) == true}, ResponderWarsContainsInitiator={responderMapFaction.FactionsAtWarWith?.Contains(initiatorMapFaction) == true}");
        });
    }

    /// <summary>Runs the test with the host's options set to these, and puts the old ones back.</summary>
    protected static void WithModOptions(ModOptionsData options, Action test)
    {
        var previousOptions = ModConfigProvider.ModOptions;
        ModConfigProvider.ModOptions = new ModOptions(options);
        try
        {
            test();
        }
        finally
        {
            ModConfigProvider.ModOptions = previousOptions;
        }
    }

    protected void AssertPeaceMade(EnvironmentInstance instance, string initiatorFactionId, string responderFactionId)
    {
        instance.Call(() =>
        {
            Assert.True(TryGetFaction(instance, initiatorFactionId, out var initiatorFaction));
            Assert.True(TryGetFaction(instance, responderFactionId, out var responderFaction));
            var initiatorMapFaction = initiatorFaction!.MapFaction;
            var responderMapFaction = responderFaction!.MapFaction;
            Assert.NotNull(initiatorMapFaction);
            Assert.NotNull(responderMapFaction);
            Assert.False(
                VillageHostileFactionStanceHelper.AreHostile(initiatorMapFaction, responderMapFaction),
                $"Expected {GetFactionDebugName(instance, initiatorMapFaction)} to be at peace with {GetFactionDebugName(instance, responderMapFaction)}. InitiatorWarsContainsResponder={initiatorMapFaction.FactionsAtWarWith?.Contains(responderMapFaction) == true}, ResponderWarsContainsInitiator={responderMapFaction.FactionsAtWarWith?.Contains(initiatorMapFaction) == true}");
        });
    }

    protected void AssertPlayerBattleMapEvent(
        EnvironmentInstance instance,
        string mapEventId,
        string initiatorPartyId,
        string responderPartyId)
    {
        instance.Call(() =>
        {
            Assert.True(instance.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
            Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));

            Assert.Same(mapEvent, initiatorParty.MapEvent);
            Assert.Same(mapEvent, responderParty.MapEvent);
            Assert.Same(mapEvent.AttackerSide, initiatorParty.MapEventSide);
            Assert.Same(mapEvent.DefenderSide, responderParty.MapEventSide);
            Assert.Contains(mapEvent.AttackerSide.Parties, party => party.Party == initiatorParty);
            Assert.Contains(mapEvent.DefenderSide.Parties, party => party.Party == responderParty);

            if (initiatorParty.MobileParty?.IsControlledByThisInstance() == true ||
                responderParty.MobileParty?.IsControlledByThisInstance() == true)
            {
                var expectedSide = initiatorParty.MobileParty?.IsControlledByThisInstance() == true
                    ? BattleSideEnum.Attacker
                    : BattleSideEnum.Defender;
                var expectedOpponentSide = expectedSide == BattleSideEnum.Attacker
                    ? BattleSideEnum.Defender
                    : BattleSideEnum.Attacker;

                var expectedEncounteredParty = expectedSide == BattleSideEnum.Attacker
                    ? responderParty
                    : initiatorParty;

                Assert.NotNull(PlayerEncounter.Current);
                Assert.Same(mapEvent, PlayerEncounter.Battle);
                Assert.Same(initiatorParty, PlayerEncounter.Current._attackerParty);
                Assert.Same(responderParty, PlayerEncounter.Current._defenderParty);
                Assert.Same(expectedEncounteredParty, PlayerEncounter.EncounteredParty);
                Assert.Equal(expectedSide, PlayerEncounter.Current.PlayerSide);
                Assert.Equal(expectedOpponentSide, PlayerEncounter.Current.OpponentSide);
                Assert.True(PlayerEncounter.Current.IsJoinedBattle);
            }
        }, MapEventDisabledMethods);
    }

    protected static void WithGlobalStrings(Action action)
    {
        var previousTexts = GameTexts._gameTextManager;
        try
        {
            GameTexts._gameTextManager = new GameTextManager();
            var strings = new XmlDocument();
            strings.Load(Path.Combine(AppContext.BaseDirectory, "global_strings.xml"));
            GameTexts._gameTextManager.LoadFromXML(strings);
            action();
        }
        finally
        {
            GameTexts._gameTextManager = previousTexts;
        }
    }

    // Call inside Server.Call. Gives the headless campaign a sea face and the town encounter distance AnchorPoint.IsAtSettlement reads.
    protected void UseNavalMap()
    {
        var map = new Mock<IMapScene>();
        map.Setup(scene => scene.GetFaceTerrainType(It.IsAny<PathFaceRecord>())).Returns(TerrainType.Water);
        Campaign.Current._mapSceneWrapper = map.Object;
        var models = Campaign.Current.Models.GetGameModels().ToList();
        models.Add(new DefaultEncounterModel());
        models.Add(new NavalPartyNavigationModel());
        var gameModels = new GameModels(models);
        Server.GameInstance.Game._gameModelManagers[typeof(GameModels)] = gameModels;
        Campaign.Current._gameModels = gameModels;
    }

    private sealed class NavalPartyNavigationModel : DefaultPartyNavigationModel
    {
        public override bool IsTerrainTypeValidForNavigationType(TerrainType terrainType, MobileParty.NavigationType navigationType) =>
            navigationType == MobileParty.NavigationType.Naval
                ? terrainType == TerrainType.Water
                : base.IsTerrainTypeValidForNavigationType(terrainType, navigationType);
    }
}
