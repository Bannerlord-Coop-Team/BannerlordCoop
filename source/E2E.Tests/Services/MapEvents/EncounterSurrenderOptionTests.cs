using Common.Util;
using E2E.Tests.Environment.Instance;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Initialization;
using GameInterface.Services.MapEvents.Patches;
using HarmonyLib;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Localization;
using Xunit.Abstractions;

namespace E2E.Tests.Services.MapEvents;

/// <summary>
/// Availability of the encounter menu's Surrender option on a client, driven through the REAL (patched)
/// <c>EncounterGameMenuBehavior.game_menu_encounter_surrender_on_condition</c>:
/// <list type="bullet">
/// <item>An incapacitated defender — wounded main hero, no healthy member in its own party — is always offered
/// surrender, even while its side still counts healthy troops elsewhere (the client-side lag that natively hides
/// the option and soft-locks the player: attack is blocked by the wound, send-troops by the mode claim, get-away
/// by its troop cost, and a defender has no plain leave).</item>
/// <item>While a live mission or an auto-resolve simulation owns the event (<see cref="BattleModeRegistry"/>),
/// the option is shown but refused, and the claim's release restores it — one player's surrender must not
/// conclude a battle other players are resolving (BR-001's exclusivity extended to surrender; the authoritative
/// server backstop is covered by <c>BattleSurrenderTests</c>).</item>
/// <item>A defender that can still fight gains nothing: the option keeps its native gating.</item>
/// </list>
/// </summary>
public class EncounterSurrenderOptionTests : MapEventTestBase
{
    public EncounterSurrenderOptionTests(ITestOutputHelper output) : base(output) { }

    /// <summary>
    /// The reported soft-lock: the defender's own party is spent (wounded hero, nobody healthy) while the
    /// client's view of the side still counts healthy troops in another party, so native's side-spent branch
    /// (<c>DefenderSide.TroopCount == own NumberOfHealthyMembers</c>) stays false and native alone would show
    /// no surrender. The coop condition must offer it enabled.
    /// </summary>
    [Fact]
    public void IncapacitatedDefender_WithHealthyTroopsElsewhereOnSide_GetsSurrenderOption()
    {
        var (ctx, client) = SetupIncapacitatedDefenderInBattle(withHealthyAllyOnSide: true);

        client.Call(() =>
        {
            // The state native hides surrender in: the side still counts healthy members the player's own
            // party does not have — the native side-spent branch is false, so a shown option is the coop fix.
            Assert.NotEqual(
                PartyBase.MainParty.NumberOfHealthyMembers,
                MobileParty.MainParty.MapEvent.DefenderSide.TroopCount);

            var (shown, args) = InvokeSurrenderCondition();

            Assert.True(shown, "an incapacitated defender must always be offered surrender");
            Assert.True(args.IsEnabled);
            Assert.Equal(GameMenuOption.LeaveType.Surrender, args.optionLeaveType);
        }, MapEventDisabledMethods);
    }

    /// <summary>
    /// While a live mission owns the event, the incapacitated defender's surrender is shown but refused
    /// (another player is fighting the battle); the claim's release (the state the mission-end broadcast
    /// leaves behind) restores the enabled option.
    /// </summary>
    [Fact]
    public void IncapacitatedDefender_WhileMissionOwnsEvent_SurrenderRefusedUntilRelease()
        => AssertSurrenderRefusedWhileClaimed(BattleStartMode.Mission);

    /// <summary>
    /// Same refusal while an auto-resolve simulation owns the event (another player is simulating the battle).
    /// </summary>
    [Fact]
    public void IncapacitatedDefender_WhileSimulationOwnsEvent_SurrenderRefusedUntilRelease()
        => AssertSurrenderRefusedWhileClaimed(BattleStartMode.Simulation);

    /// <summary>
    /// The claim refusal also applies when NATIVE offers the option (a defender whose whole side is spent):
    /// no surrender may conclude a claimed event, whoever enabled the option.
    /// </summary>
    [Fact]
    public void SoloSpentDefender_NativeSurrender_RefusedWhileEventClaimed()
    {
        var (ctx, client) = SetupIncapacitatedDefenderInBattle(withHealthyAllyOnSide: false);

        client.Call(() =>
        {
            // Native's own side-spent branch holds here (the party is the whole side): surrender is native-shown.
            Assert.Equal(
                PartyBase.MainParty.NumberOfHealthyMembers,
                MobileParty.MainParty.MapEvent.DefenderSide.TroopCount);

            BattleModeRegistry.Begin(ctx.MapEventId, BattleStartMode.Mission);
            try
            {
                var (shown, args) = InvokeSurrenderCondition();

                Assert.True(shown);
                Assert.False(args.IsEnabled, "surrender must be refused while a mission resolves the event");
            }
            finally
            {
                BattleModeRegistry.End();
            }
        }, MapEventDisabledMethods);
    }

    /// <summary>
    /// The client's battle request timed out (slow host), so the encounter menu was opened without a battle:
    /// the encounter has no map event and the main party is in none. Surrender is shown but refused. When the
    /// server's battle lands late through the real battle party attach, the encounter menu is re-entered so
    /// vanilla's init adopts the battle (instead of refreshing option conditions that dereference
    /// PlayerEncounter.Battle and throw), and Surrender enables.
    /// </summary>
    [Fact]
    public void WoundedPlayer_AfterBattleRequestTimeout_LateArrivalReentersMenuAndEnablesSurrender()
    {
        var ctx = CreateServerMapEvent();
        var partyId = CreateServerParty();
        var client = Clients.First();
        var initializations = 0;

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
            Campaign.Current.MainParty = party;
            Assert.Null(MobileParty.MainParty.MapEvent);
        }, MapEventDisabledMethods);
        EnsureClientMenuModels(client, effectiveMorale: 0f);
        client.Call(() => Campaign.Current.Models.PartyMoraleModel = new FixedPartyMoraleModel(0f));
        MakeMainPartyIncapacitated(client);
        SetMockPlayerEncounter(client);
        OpenTimedOutEncounterMenu(client, () => initializations++);

        client.Call(() =>
        {
            var (shown, args) = InvokeSurrenderCondition();

            Assert.True(shown);
            Assert.False(args.IsEnabled, "surrender must wait for the server's battle");
            Assert.Equal("Waiting for the server to set up the battle.", args.Tooltip?.ToString());
        }, MapEventDisabledMethods);

        JoinServerPartyToSide(ctx.MapEventId, partyId, BattleSideEnum.Defender);

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MapEvent>(ctx.MapEventId, out var mapEvent));
            Assert.Same(mapEvent, MobileParty.MainParty.MapEvent);

            Assert.Equal(1, initializations);
            Assert.Same(mapEvent, PlayerEncounter.Battle);

            // The option that threw on the plain refresh now evaluates against the adopted battle.
            InvokeEncounterCondition("game_menu_encounter_leave_your_soldiers_behind_on_condition");

            var (shown, args) = InvokeSurrenderCondition();
            Assert.True(shown);
            Assert.True(args.IsEnabled, "surrender must enable once the late battle is adopted");
        }, MapEventDisabledMethods);
    }

    /// <summary>
    /// Opens the "encounter" menu the way a timed out battle request leaves it: no battle on the encounter. Its
    /// init mirrors the branch of vanilla's <c>game_menu_encounter_on_init</c> that adopts a battle the main party
    /// is already in (<c>PlayerEncounter.Init()</c>); the rest of that init needs live UI state the harness lacks.
    /// </summary>
    private static void OpenTimedOutEncounterMenu(EnvironmentInstance client, Action onInit)
    {
        client.Call(() =>
        {
            var starter = new CampaignGameStarter(Campaign.Current.GameMenuManager, Campaign.Current.ConversationManager);
            starter.AddGameMenu("encounter", "Encounter", _ =>
            {
                onInit();
                if (PlayerEncounter.Battle == null && MobileParty.MainParty.MapEvent != null)
                    PlayerEncounter.Init();
            });
            starter.AddGameMenuOption("encounter", "leave_soldiers_behind", "Leave soldiers behind",
                _ => InvokeEncounterCondition("game_menu_encounter_leave_your_soldiers_behind_on_condition"),
                _ => { });

            var state = Game.Current.GameStateManager.CreateState<MapState>();
            state._menuContext = ObjectHelper.SkipConstructor<MenuContext>();
            state._menuContext.GameMenu = Campaign.Current.GameMenuManager.GetGameMenu("encounter");
            Game.Current.GameStateManager._gameStates.Add(state);
        });
    }

    private static bool InvokeEncounterCondition(string conditionName) => InvokeEncounterMenuCondition(conditionName).shown;

    /// <summary>
    /// A map event that reached the client but is still initializing (barrier pending) refuses surrender the
    /// same way, because the server cannot resolve a request for it yet.
    /// </summary>
    [Fact]
    public void IncapacitatedDefender_WhileEncounterMapEventInitializing_SurrenderRefused()
    {
        var (_, client) = SetupIncapacitatedDefenderInBattle(withHealthyAllyOnSide: true);
        SetMockPlayerEncounter(client);

        client.Call(() =>
        {
            var pendingMapEvent = ObjectHelper.SkipConstructor<MapEvent>();
            var barrier = client.Resolve<IMapEventInitializationBarrier>();
            barrier.Register(pendingMapEvent);
            Assert.True(barrier.IsPending(pendingMapEvent));
            PlayerEncounter.Current._mapEvent = pendingMapEvent;

            var (shown, args) = InvokeSurrenderCondition();

            Assert.True(shown);
            Assert.False(args.IsEnabled, "surrender must wait until the map event finishes initializing");
        }, MapEventDisabledMethods);
    }

    /// <summary>
    /// No over-opening: a defender whose main hero can still fight keeps the native gating (no surrender).
    /// </summary>
    [Fact]
    public void HealthyDefender_SurrenderKeepsNativeGating()
    {
        var (_, client) = SetupDefenderInBattle(withHealthyAllyOnSide: true);

        client.Call(() =>
        {
            var hero = Hero.MainHero;
            Assert.NotNull(hero);
            hero._health = 100;
            Assert.False(hero.IsWounded);

            var (shown, _) = InvokeSurrenderCondition();

            Assert.False(shown, "a defender that can still fight must not gain a surrender option");
        }, MapEventDisabledMethods);
    }

    /// <summary>
    /// No over-opening: a wounded defender whose own party still has healthy members can send its troops
    /// instead, so the option keeps the native gating (no surrender).
    /// </summary>
    [Fact]
    public void WoundedDefenderWithOwnHealthyTroops_SurrenderKeepsNativeGating()
    {
        var (ctx, client) = SetupDefenderInBattle(withHealthyAllyOnSide: true);

        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        SeedPartyTroopOnAll(ctx.DefenderPartyId, troopId, 3);

        client.Call(() =>
        {
            var hero = Hero.MainHero;
            Assert.NotNull(hero);
            hero._health = 1;
            Assert.True(hero.IsWounded);
            Assert.True(PartyBase.MainParty.NumberOfHealthyMembers > 0);

            var (shown, _) = InvokeSurrenderCondition();

            Assert.False(shown, "a wounded defender with healthy troops of its own must not gain a surrender option");
        }, MapEventDisabledMethods);
    }

    /// <summary>
    /// Native shows "Leave it to the others" when an ally has healthy troops, then disables it from the empty
    /// main party's morale. Coop must leave the option enabled so the allied force can be simulated.
    /// </summary>
    [Fact]
    public void IncapacitatedDefender_WithHealthyAlliedParty_CanLeaveBattleToOthers()
    {
        var (ctx, client) = SetupIncapacitatedDefenderInBattle(
            withHealthyAllyOnSide: true,
            effectiveMorale: 0f);
        SetDefenderPlayerEncounter(client, ctx);

        client.Call(() =>
        {
            var (shown, args) = InvokeOrderAttackCondition();

            Assert.True(shown);
            Assert.True(args.IsEnabled, "healthy allied troops should be allowed to simulate the field battle");
        }, MapEventDisabledMethods);
    }

    /// <summary>The existing mission claim still takes precedence over the allied-force exception.</summary>
    [Fact]
    public void IncapacitatedDefender_WithHealthyAlliedParty_CannotSimulateWhileMissionOwnsEvent()
    {
        var (ctx, client) = SetupIncapacitatedDefenderInBattle(
            withHealthyAllyOnSide: true,
            effectiveMorale: 0f);
        SetDefenderPlayerEncounter(client, ctx);

        client.Call(() =>
        {
            BattleModeRegistry.Begin(ctx.MapEventId, BattleStartMode.Mission);
            try
            {
                var (shown, args) = InvokeOrderAttackCondition();

                Assert.True(shown);
                Assert.False(args.IsEnabled);
            }
            finally
            {
                BattleModeRegistry.End();
            }
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void IncapacitatedDefender_InPracticeBattle_CannotSurrenderOrSendTroops()
    {
        var (ctx, client) = SetupIncapacitatedDefenderInBattle(
            withHealthyAllyOnSide: true,
            effectiveMorale: 0f);
        SetDefenderPlayerEncounter(client, ctx);

        client.Call(() =>
        {
            var (surrenderShown, surrenderArgs) = InvokeSurrenderCondition();
            var (sendTroopsShown, sendTroopsArgs) = InvokeOrderAttackCondition();
            Assert.True(surrenderShown && surrenderArgs.IsEnabled);
            Assert.True(sendTroopsShown && sendTroopsArgs.IsEnabled);

            client.Resolve<IPracticeBattleRegistry>().Mark(client.GetRegisteredObject<MapEvent>(ctx.MapEventId));

            (surrenderShown, surrenderArgs) = InvokeSurrenderCondition();
            (sendTroopsShown, sendTroopsArgs) = InvokeOrderAttackCondition();
            Assert.True(surrenderShown);
            Assert.False(surrenderArgs.IsEnabled, "nobody is taken prisoner in a practice battle");
            Assert.True(sendTroopsShown);
            Assert.False(sendTroopsArgs.IsEnabled, "a practice battle is never simulated");
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void DefendingLeader_InPracticeBattle_CanLeaveInsteadOfTryingToGetAway()
    {
        var (ctx, client) = SetupDefenderInBattle(withHealthyAllyOnSide: false);
        SetDefenderPlayerEncounter(client, ctx);

        client.Call(() =>
        {
            Campaign.Current._gameModels = new GameModels(
                Campaign.Current.Models.GetGameModels().Append(new GetAwayAllowedModel()).ToList());
            var (shown, args) = InvokeGetAwayCondition();
            Assert.True(shown && args.IsEnabled);
            Assert.False(InvokeEncounterCondition("game_menu_encounter_leave_on_condition"));

            client.Resolve<IPracticeBattleRegistry>().Mark(client.GetRegisteredObject<MapEvent>(ctx.MapEventId));

            (shown, args) = InvokeGetAwayCondition();
            Assert.True(shown);
            Assert.False(args.IsEnabled, "getting away leaves soldiers behind as losses");
            Assert.Equal(BattleModeEncounterOptionsPatch.PracticeBattleTooltip.ToString(), args.Tooltip?.ToString());

            (shown, args) = InvokeEncounterMenuCondition("game_menu_encounter_leave_on_condition");
            Assert.True(shown && args.IsEnabled);
        }, MapEventDisabledMethods);
    }

    // ------------------------------------------------------------------
    // Drivers
    // ------------------------------------------------------------------

    private void AssertSurrenderRefusedWhileClaimed(BattleStartMode mode)
    {
        var (ctx, client) = SetupIncapacitatedDefenderInBattle(withHealthyAllyOnSide: true);

        client.Call(() =>
        {
            BattleModeRegistry.Begin(ctx.MapEventId, mode);
            try
            {
                var (shown, args) = InvokeSurrenderCondition();

                Assert.True(shown);
                Assert.False(args.IsEnabled, $"surrender must be refused while a {mode} resolves the event");
                Assert.NotNull(args.Tooltip);
            }
            finally
            {
                BattleModeRegistry.End();
            }

            // The released claim restores the option — the live path is NetworkBattleModeSet → Unclaimed.
            var (shownAfter, argsAfter) = InvokeSurrenderCondition();

            Assert.True(shownAfter);
            Assert.True(argsAfter.IsEnabled);
        }, MapEventDisabledMethods);
    }

    /// <summary>Runs the real (Harmony-patched) surrender menu condition in the calling instance's scope.</summary>
    private static (bool shown, MenuCallbackArgs args) InvokeSurrenderCondition()
        => InvokeEncounterMenuCondition("game_menu_encounter_surrender_on_condition");

    /// <summary>Runs the real (Harmony-patched) Try to get away menu condition in the calling instance's scope.</summary>
    private static (bool shown, MenuCallbackArgs args) InvokeGetAwayCondition()
        => InvokeEncounterMenuCondition("game_menu_encounter_leave_your_soldiers_behind_on_condition");

    /// <summary>Runs the real (Harmony-patched) order-attack menu condition in the calling instance's scope.</summary>
    private static (bool shown, MenuCallbackArgs args) InvokeOrderAttackCondition()
        => InvokeEncounterMenuCondition("game_menu_encounter_order_attack_on_condition");

    // ------------------------------------------------------------------
    // Setup
    // ------------------------------------------------------------------

    /// <summary>
    /// Battle with the first client's <see cref="MobileParty.MainParty"/> as the defender, at the encounter
    /// state the surrender condition reads. Optionally reinforces the defender side with a server-created
    /// party carrying healthy troops — the "side still counts healthy members" shape of the soft-lock.
    /// </summary>
    private (MapEventContext ctx, EnvironmentInstance client) SetupDefenderInBattle(
        bool withHealthyAllyOnSide,
        float effectiveMorale = 50f)
    {
        var ctx = CreateServerMapEvent();
        var client = Clients.First();

        if (withHealthyAllyOnSide)
        {
            var allyPartyId = JoinNewServerPartyToSide(ctx.MapEventId, BattleSideEnum.Defender);
            var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
            SeedPartyTroopOnAll(allyPartyId, troopId, 3);
        }

        SetMainPartyInBattle(client, ctx.DefenderPartyId);
        EnsureClientMenuModels(client, effectiveMorale);

        return (ctx, client);
    }

    /// <summary>Defender battle state plus the incapacitation: wounded main hero, no healthy member left in
    /// the main party — the reported soft-lock state.</summary>
    private (MapEventContext ctx, EnvironmentInstance client) SetupIncapacitatedDefenderInBattle(
        bool withHealthyAllyOnSide,
        float effectiveMorale = 50f)
    {
        var (ctx, client) = SetupDefenderInBattle(withHealthyAllyOnSide, effectiveMorale);
        MakeMainPartyIncapacitated(client);
        return (ctx, client);
    }

    private void SetDefenderPlayerEncounter(EnvironmentInstance client, MapEventContext ctx)
    {
        SetMockPlayerEncounter(client, ctx.AttackerPartyId, ctx.MapEventId);

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(ctx.AttackerPartyId, out var attacker));
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(ctx.DefenderPartyId, out var defender));

            var encounter = PlayerEncounter.Current;
            encounter._attackerParty = attacker.Party;
            encounter._defenderParty = defender.Party;
            encounter.PlayerSide = BattleSideEnum.Defender;
            encounter.OpponentSide = BattleSideEnum.Attacker;
        }, MapEventDisabledMethods);
    }

    /// <summary>Makes <paramref name="partyId"/> the client's <see cref="MobileParty.MainParty"/> and asserts
    /// it is currently in the battle. Runs in the client's static scope, where <c>Campaign.Current</c> resolves
    /// to that client.</summary>
    private void SetMainPartyInBattle(EnvironmentInstance client, string partyId)
    {
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
            Campaign.Current.MainParty = party;
            Assert.Same(party, MobileParty.MainParty);
            Assert.NotNull(MobileParty.MainParty.Party.MapEventSide);
        }, MapEventDisabledMethods);
    }

    /// <summary>Wounds the client's main hero (the roster-independent hero the menu conditions read) and
    /// empties the main party's roster — the reported "injured and does not have troops" state, leaving
    /// <see cref="PartyBase.NumberOfHealthyMembers"/> at 0.</summary>
    private void MakeMainPartyIncapacitated(EnvironmentInstance client)
    {
        client.Call(() =>
        {
            using (new AllowedThread())
            {
                var hero = Hero.MainHero;
                Assert.NotNull(hero);
                // The publicized health field skips the HitPoints setter's wounded-transition dispatch,
                // which needs live campaign UI state the harness does not have.
                hero._health = 1;
                Assert.True(hero.IsWounded, "main hero should be wounded");

                // Remove by each element's actual counts (the EmptyRoster pattern) — wholesale wounding is
                // unreliable for hero elements, whose roster wounded count follows the hero's own state.
                var roster = PartyBase.MainParty.MemberRoster;
                for (int i = roster.Count - 1; i >= 0; i--)
                {
                    var element = roster.GetElementCopyAtIndex(i);
                    roster.AddToCountsAtIndex(i, -element.Number, -element.WoundedNumber, 0, false);
                }
            }

            Assert.Equal(0, PartyBase.MainParty.NumberOfHealthyMembers);
        }, MapEventDisabledMethods);
    }

    /// <summary>
    /// The harness Campaign boots without <c>Campaign.Models</c>. The surrender condition walks two of them:
    /// <c>CharacterStatsModel.WoundedHitPointLimit</c> (via <see cref="Hero.IsWounded"/>) and, for a wounded
    /// hero, <c>PartyMoraleModel</c> (native's broken-morale branch via <see cref="MobileParty.Morale"/>).
    /// The morale model is a fixed mid-scale stand-in: the live mid-battle client state the soft-lock
    /// reproduces (base 50, battle penalties not landed), high enough that the broken-morale branch stays
    /// false without walking the default model's food/wage/party-size dependencies.
    /// </summary>
    private void EnsureClientMenuModels(EnvironmentInstance client, float effectiveMorale)
    {
        client.Call(() =>
        {
            if (Campaign.Current.Models != null) return;

            var models = new List<GameModel>
            {
                new DefaultCharacterStatsModel(),
                new FixedPartyMoraleModel(effectiveMorale),
            };

            var gameModels = client.GameInstance.Game.AddGameModelsManager<GameModels>(models);
            AccessTools.Field(typeof(Campaign), "_gameModels").SetValue(Campaign.Current, gameModels);
        });
    }

    /// <summary>The menu models leave out the sacrifice model, which the Try to get away option asks first.</summary>
    private sealed class GetAwayAllowedModel : DefaultTroopSacrificeModel
    {
        public override bool CanPlayerGetAwayFromEncounter(out TextObject explanation)
        {
            explanation = null;
            return true;
        }
    }

    private sealed class FixedPartyMoraleModel : PartyMoraleModel
    {
        private readonly float effectiveMorale;

        public FixedPartyMoraleModel(float effectiveMorale)
        {
            this.effectiveMorale = effectiveMorale;
        }

        public override float HighMoraleValue => 70f;
        public override int GetDailyStarvationMoralePenalty(PartyBase party) => 0;
        public override int GetDailyNoWageMoralePenalty(MobileParty party) => 0;
        public override float GetStandardBaseMorale(PartyBase party) => 50f;
        public override float GetVictoryMoraleChange(PartyBase party) => 0f;
        public override float GetDefeatMoraleChange(PartyBase party) => 0f;
        public override ExplainedNumber GetEffectivePartyMorale(MobileParty party, bool includeDescription = false)
            => new ExplainedNumber(effectiveMorale, includeDescription);
    }
}
