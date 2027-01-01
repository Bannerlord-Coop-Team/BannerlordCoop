using Coop.Api.Messaging;
using Common.Util;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Services.MapEvents;
using E2E.Tests.Util;
using GameInterface.Services.Heroes.Interfaces;
using GameInterface.Services.Heroes.Messages;
using GameInterface.Services.MobileParties.Handlers;
using GameInterface.Services.PlayerCaptivityService.Handlers;
using GameInterface.Services.Players.Data;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using Xunit.Abstractions;

namespace E2E.Tests.Services.SiegeEvents;

public class RejoinInSettlementTests : MapEventTestBase
{
    private EnvironmentInstance Client => Clients.First();

    public RejoinInSettlementTests(ITestOutputHelper output) : base(output) { }

    // SwitchToPlayer runs while the map screen loads, so restoring the encounter there would block on the server mid-load
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SwitchToPlayer_PartyInSettlement_QueuesTheEncounterRestoreUnlessCaptive(bool captive)
    {
        var partyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        using var menuRecorder = new MethodCallRecorder(Priority.First,
            AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ActivateGameMenu), new[] { typeof(string) }));

        // The restore reads the global state manager, which the harness leaves unset.
        var previousStates = GameStateManager.Current;
        try
        {
            Client.Call(() =>
            {
                var party = Client.GetRegisteredObject<MobileParty>(partyId);
                var settlement = Client.GetRegisteredObject<Settlement>(settlementId);
                var hero = party.LeaderHero;
                Assert.True(Client.ObjectManager.TryGetId(hero, out var heroId));
                Assert.True(Client.ObjectManager.TryGetId(hero.Clan, out var clanId));
                Assert.True(Client.ObjectManager.TryGetId(hero.CharacterObject, out var characterId));
                party._currentSettlement = settlement;
                var states = GameStateManager.Current = Game.Current.GameStateManager;
                states._gameStates.Add(states.CreateState<MapState>());
                if (captive)
                {
                    using (new AllowedThread())
                    {
                        hero._heroState = Hero.CharacterStates.Prisoner;
                        hero.PartyBelongedToAsPrisoner = settlement.Party;
                        settlement.Party.PrisonRoster.AddToCounts(hero.CharacterObject, 1);
                    }
                }

                Client.Resolve<IHeroInterface>().SwitchToPlayer(new Player("rejoined", heroId, partyId, clanId, characterId));

                Assert.Same(settlement, party.CurrentSettlement);
                Assert.Null(PlayerEncounter.Current);
            }, new[]
            {
                AccessTools.Method(typeof(InteractionsInitializationHandler), "Handle", new[] { typeof(MessagePayload<PlayerHeroChanged>) }),
                AccessTools.Method(typeof(PlayerCaptivityClientHandler), "Handle_PlayerCaptivityChanged"),
            });
            Client.PumpGameThread();

            Client.Call(() => Assert.Equal(captive, PlayerEncounter.Current == null));
        }
        finally
        {
            // Replacing the manager pops its states, and popping the last one ends the game
            GameStateManager.Current?._gameStates.Clear();
            GameStateManager.Current = previousStates;
        }
    }
}
