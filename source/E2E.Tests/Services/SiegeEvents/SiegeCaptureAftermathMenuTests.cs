using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Services.MapEvents;
using E2E.Tests.Util;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.SiegeEvents.Interfaces;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.GameMenus.GameMenuInitializationHandlers;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using Xunit.Abstractions;

namespace E2E.Tests.Services.SiegeEvents;

/// <summary>Tests which menu opens for a relief defender and a victorious besieger during a castle wall assault.</summary>
public class SiegeCaptureAftermathMenuTests : MapEventTestBase
{
    public SiegeCaptureAftermathMenuTests(ITestOutputHelper output) : base(output)
    {
    }

    [Fact]
    public void RelieveOwnCastle_DuringWallAssault_ContinuesTheDefendersEncounter()
    {
        var client = Clients.First();
        var (castleId, ownerPartyId, _, _) = CreateCastleAssault();
        StageClientOnAssault(client, castleId, ownerPartyId, playerIsBesieger: false);
        var router = client.Resolve<TestNetworkRouter>();
        router.SetLatency(client.NetPeer, Server.NetPeer, TimeSpan.FromMilliseconds(50));

        client.Call(() =>
        {
            var castle = client.GetRegisteredObject<Settlement>(castleId);
            Assert.NotNull(castle.OwnerClan);
            Assert.Same(Hero.MainHero.Clan, castle.OwnerClan);
            Assert.Null(MobileParty.MainParty.MapEvent);
            PlayerEncounter.Start();
            PlayerEncounter.Current.SetupFields(PartyBase.MainParty, castle.Party);
            // The menu opens before the server attaches the outside defender and changes Siege to SiegeOutside.
            AssertMenuAfter(client, "encounter", () =>
                new EncounterGameMenuBehavior().game_menu_join_encounter_help_defenders_on_consequence(
                    new MenuCallbackArgs(Campaign.Current.CurrentMenuContext, null)));
            Assert.Same(castle.Party.MapEvent, PlayerEncounter.Battle);
            Assert.True(PlayerEncounter.Battle.IsSiegeAssault);
            Assert.Equal(BattleSideEnum.Defender, PlayerEncounter.Current.PlayerSide);
        }, new[] { AccessTools.Method(typeof(PlayerEncounter), nameof(PlayerEncounter.CalculateStrengthOfParties)) });

        var request = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestJoinBattle>());
        Assert.Equal(BattleSideEnum.Defender, request.Side);
        Server.Call(() => router.RunUntilIdle(), MapEventDisabledMethods);
        Assert.True(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkJoinBattleReply>()).Accepted);
        client.Call(() =>
        {
            var battle = client.GetRegisteredObject<MapEvent>(request.MapEventId);
            Assert.Same(battle.DefenderSide, PartyBase.MainParty.MapEventSide);
            PlayerEncounter.Update();
            Assert.Same(battle, PlayerEncounter.Battle);
            Assert.Equal(PlayerEncounterState.Wait, PlayerEncounter.Current.EncounterState);
            Assert.False(battle.HasWinner);
        });
    }

    [Fact]
    public void CaptureCastle_AfterWinningWallAssault_OpensAftermathForBesieger()
    {
        var client = Clients.First();
        var (castleId, _, besiegerId, _) = CreateCastleAssault();
        StageClientOnAssault(client, castleId, besiegerId, playerIsBesieger: true);
        client.Call(() =>
        {
            var castle = client.GetRegisteredObject<Settlement>(castleId);
            Assert.NotSame(Hero.MainHero.Clan, castle.OwnerClan);
            PlayerEncounter.Init();
            Assert.Same(PartyBase.MainParty, PlayerEncounter.Battle.AttackerSide.LeaderParty);
            Assert.Equal(BattleSideEnum.Attacker, PlayerEncounter.Current.PlayerSide);
        });

        // Deliver the victory and ownership while the client still has its pre-mission encounter.
        using (new MethodCallRecorder(Priority.First, AccessTools.Method(typeof(MapEvent), nameof(MapEvent.OnBattleWon))))
        {
            Server.Call(() =>
            {
                var castle = Server.GetRegisteredObject<Settlement>(castleId);
                var battle = castle.Party.MapEvent;
                battle.BattleState = BattleState.AttackerVictory;
                var besiegerClan = battle.AttackerSide.LeaderParty.MobileParty.ActualClan;
                Assert.True(Server.ObjectManager.TryGetId(castle.Town, out var townId));
                Assert.True(Server.ObjectManager.TryGetId(besiegerClan, out var clanId));
                TestEnvironment.AssertReferenceField<Town, Clan>(nameof(Town._ownerClan), townId, clanId, castle.OwnerClan);
            });
        }

        client.Call(() =>
        {
            Assert.Equal(BattleSideEnum.Attacker, PlayerEncounter.Battle.WinningSide);
            Assert.Same(Hero.MainHero.Clan, PlayerEncounter.EncounterSettlement.OwnerClan);
            AssertMenuAfter(client, "menu_settlement_taken", () => GameMenu.SwitchToMenu("encounter"));
        });
    }

    private static void AssertMenuAfter(EnvironmentInstance client, string expectedMenu, Action openMenu)
    {
        var castle = PlayerEncounter.EncounterSettlement;
        // Skip the castle entry and vanilla encounter UI, but let the encounter behavior redirect the menu.
        using var engineCalls = new MethodCallRecorder(Priority.First,
            AccessTools.Method(typeof(PlayerEncounter), nameof(PlayerEncounter.Finish)),
            AccessTools.Method(typeof(EnterSettlementAction), nameof(EnterSettlementAction.ApplyForParty)),
            AccessTools.Method(typeof(EncounterManager), nameof(EncounterManager.StartSettlementEncounter)),
            AccessTools.Method(typeof(DefaultEncounter), nameof(DefaultEncounter.game_menu_encounter_on_init)));
        using var menus = new MethodCallRecorder(Priority.First, runOriginal: true,
            AccessTools.Method(typeof(GameMenu), nameof(GameMenu.SwitchToMenu)));
        try
        {
            openMenu();
            Assert.Equal(expectedMenu, menus.MenusFor(client).LastOrDefault());
        }
        finally
        {
            client.Resolve<ISiegeEventInterface>().ReleaseLocalAftermathChoice(castle);
        }
    }
}
