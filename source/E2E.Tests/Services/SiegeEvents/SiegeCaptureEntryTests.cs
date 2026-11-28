using Common.Commands;
using E2E.Tests.Services.MapEvents;
using GameInterface.Tests.Utils;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.SiegeEvents;

/// <summary>
/// An AI siege capture finalized on the server enters its capturer once the battle lets go of it, so vanilla's
/// garrison logic runs for the conquest and clears <c>GarrisonTroopsCampaignBehavior._newlyConqueredFortification</c>.
/// </summary>
public class SiegeCaptureEntryTests : MapEventTestBase
{
    public SiegeCaptureEntryTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void AiSiegeCapture_EntersCapturerAndClearsNewlyConqueredFortification()
    {
        var context = CreateServerMapEvent();
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var townId = TestEnvironment.CreateRegisteredObject<Town>();
        var previousOwnerId = TestEnvironment.CreateRegisteredObject<Hero>();

        foreach (var client in Clients)
        {
            client.Call(() => client.GetRegisteredObject<Settlement>(settlementId)
                .SetSettlementComponent(client.GetRegisteredObject<Town>(townId)));
        }

        Server.Call(() =>
        {
            var mapEvent = Server.GetRegisteredObject<MapEvent>(context.MapEventId);
            var capturer = Server.GetRegisteredObject<MobileParty>(context.AttackerPartyId);
            var settlement = Server.GetRegisteredObject<Settlement>(settlementId);
            var town = Server.GetRegisteredObject<Town>(townId);
            var previousOwner = Server.GetRegisteredObject<Hero>(previousOwnerId);
            previousOwner.Clan.SetLeader(previousOwner);
            settlement.SetSettlementComponent(town);
            town.OwnerClan = previousOwner.Clan;

            CreateReplicableSiegeEvent(settlement, capturer);
            mapEvent.SetBattleType(MapEvent.BattleTypes.Siege);
            mapEvent.SetMapEventSettlement(settlement);
            mapEvent.BattleState = BattleState.AttackerVictory;

            var garrisons = new GarrisonTroopsCampaignBehavior();
            Settlement? conqueredAfterCapture = null;
            CampaignEvents.OnSettlementOwnerChangedEvent.AddNonSerializedListener(garrisons, garrisons.OnSettlementOwnerChanged);
            CampaignEvents.SettlementEntered.AddNonSerializedListener(garrisons, garrisons.OnSettlementEntered);
            CampaignEvents.SiegeCompletedEvent.AddNonSerializedListener(this, (Settlement captured, MobileParty party, bool won, MapEvent.BattleTypes battleType) =>
            {
                CaptureLikeSiegeCompleted(captured, party, won, battleType);
                conqueredAfterCapture = garrisons._newlyConqueredFortification;
            });
            bool gameStarted = Campaign.Current.GameStarted;
            // GarrisonTroopsCampaignBehavior.OnSettlementEntered returns early until the game has started
            Campaign.Current.GameStarted = true;
            try
            {
                // The path an AI-only battle takes on the server, from MapEvent.Update
                mapEvent.FinalizeEvent();

                Assert.True(mapEvent.IsFinalized);
                Assert.Same(settlement, conqueredAfterCapture);
                Assert.Same(settlement, capturer.CurrentSettlement);
                Assert.Null(garrisons._newlyConqueredFortification);
            }
            finally
            {
                Campaign.Current.GameStarted = gameStarted;
                CampaignEvents.OnSettlementOwnerChangedEvent.ClearListeners(garrisons);
                CampaignEvents.SettlementEntered.ClearListeners(garrisons);
                CampaignEvents.SiegeCompletedEvent.ClearListeners(this);
            }
        }, CaptureDisabledMethods);

        foreach (var client in Clients)
        {
            client.Call(() => Assert.Same(
                client.GetRegisteredObject<Settlement>(settlementId),
                client.GetRegisteredObject<MobileParty>(context.AttackerPartyId).CurrentSettlement));
        }
    }

    [Fact]
    public void AiAssaultOnEmptyCastle_CapturesItThroughTheFinalize()
    {
        var capturerId = CreateServerParty();
        var castleId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var townId = TestEnvironment.CreateRegisteredObject<Town>();
        var previousOwnerId = TestEnvironment.CreateRegisteredObject<Hero>();
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();

        foreach (var client in Clients)
        {
            client.Call(() => client.GetRegisteredObject<Settlement>(castleId)
                .SetSettlementComponent(client.GetRegisteredObject<Town>(townId)));
        }

        string? garrisonId = null;
        Server.Call(() =>
        {
            var castle = Server.GetRegisteredObject<Settlement>(castleId);
            var town = Server.GetRegisteredObject<Town>(townId);
            var previousOwner = Server.GetRegisteredObject<Hero>(previousOwnerId);
            previousOwner.Clan.SetLeader(previousOwner);
            castle.SetSettlementComponent(town);
            town._isCastle = true;
            town.OwnerClan = previousOwner.Clan;

            castle.AddGarrisonParty();
            town.GarrisonParty.MemberRoster.AddToCounts(Server.GetRegisteredObject<CharacterObject>(troopId), 40);
            Assert.True(Server.ObjectManager.TryGetId(town.GarrisonParty, out garrisonId));

            CreateReplicableSiegeEvent(castle, Server.GetRegisteredObject<MobileParty>(capturerId));
        }, CaptureDisabledMethods);
        Assert.NotNull(garrisonId);

        Server.Call(() =>
        {
            var castle = Server.GetRegisteredObject<Settlement>(castleId);
            var capturer = Server.GetRegisteredObject<MobileParty>(capturerId);
            var garrison = Server.GetRegisteredObject<MobileParty>(garrisonId!);
            var commands = Server.Resolve<ICoopCommandRegistry>();
            var args = new CoopCommandArgsFactory();
            EnsureEncounterModel();

            Assert.True(commands.ProcessCommand("coop.debug.settlements.set_garrison", args.FromValues(new[] { castleId, "0" })).Succeeded);
            Assert.True(commands.ProcessCommand("coop.debug.settlements.set_militia", args.FromValues(new[] { castleId, "0" })).Succeeded);
            Assert.Same(garrison, castle.Town.GarrisonParty);
            Assert.Equal(0, garrison.MemberRoster.TotalRegulars);

            var assault = commands.ProcessCommand("coop.debug.siege.assault", args.FromValues(new[] { castleId }));
            Assert.True(assault.Succeeded, assault.Output);
            var mapEvent = castle.Party.MapEvent;
            Assert.True(mapEvent.IsSiegeAssault);
            Assert.True(capturer.Ai.IsDisabled);

            CampaignEvents.SiegeCompletedEvent.AddNonSerializedListener(this, CaptureLikeSiegeCompleted);
            try
            {
                // The harness has no combat simulation, and an empty castle loses the first round
                mapEvent.BattleState = BattleState.AttackerVictory;
                // The map tick that finishes an AI-only battle on the server
                mapEvent.Update();

                Assert.True(mapEvent.IsFinalized);
                Assert.Same(capturer.LeaderHero.Clan, castle.OwnerClan);
                Assert.Same(castle, capturer.CurrentSettlement);
            }
            finally
            {
                CampaignEvents.SiegeCompletedEvent.ClearListeners(this);
            }
        }, CaptureDisabledMethods
            // The command's reply names the lord party, which reads hero encyclopedia links the harness can't build
            .Append(AccessTools.PropertyGetter(typeof(LordPartyComponent), nameof(LordPartyComponent.Name)))
            .ToList());

        foreach (var client in Clients)
        {
            client.Call(() => Assert.Same(
                client.GetRegisteredObject<Settlement>(castleId),
                client.GetRegisteredObject<MobileParty>(capturerId).CurrentSettlement));
        }
    }

    private IReadOnlyList<System.Reflection.MethodBase> CaptureDisabledMethods => BattleResultDisabledMethods
        .Concat(SiegeCreationDisabledMethods)
        // Taking the defeated party's members prisoner needs a live campaign world
        .Append(AccessTools.Method(typeof(MapEvent), nameof(MapEvent.CaptureDefeatedPartyMembers)))
        // The camp leave cascade needs a live campaign world, the BesiegerCamp setter itself still runs and replicates
        .Append(AccessTools.Method(typeof(MobileParty), nameof(MobileParty.OnPartyLeftSiegeInternal)))
        // The garrison transfer reads sizing models the harness doesn't have. The flag clear after it still runs.
        .Append(AccessTools.Method(typeof(GarrisonTroopsCampaignBehavior), nameof(GarrisonTroopsCampaignBehavior.CalculateSettlementGarrisonPartySizeLimitWithFoodAndWage)))
        .Append(AccessTools.Method(typeof(GarrisonTroopsCampaignBehavior), nameof(GarrisonTroopsCampaignBehavior.CalculateSettlementIdealPartySizeWithEffects)))
        .Append(AccessTools.Method(typeof(GarrisonTroopsCampaignBehavior), nameof(GarrisonTroopsCampaignBehavior.CalculateMobilePartySizeLimitWithFoodAndWage)))
        .Append(AccessTools.Method(typeof(GarrisonTroopsCampaignBehavior), nameof(GarrisonTroopsCampaignBehavior.TryToLeaveTroopsToGarrisonForParty)))
        .Append(AccessTools.Method(typeof(GarrisonTroopsCampaignBehavior), nameof(GarrisonTroopsCampaignBehavior.TryToTakeTroopsFromGarrisonForParty)))
        .ToList();

    // What KingdomManager.SiegeCompleted does for the capture, without the campaign's kingdom and army state
    private static void CaptureLikeSiegeCompleted(Settlement captured, MobileParty party, bool won, MapEvent.BattleTypes _)
    {
        // RemoveAllSiegeParties empties the camp, which the disabled leave cascade would otherwise do
        party.BesiegerCamp = null;
        captured.SiegeEvent.BesiegerCamp._besiegerParties.Clear();
        ChangeOwnerOfSettlementAction.ApplyBySiege(party.LeaderHero, party.LeaderHero, captured);
        EnterSettlementAction.ApplyForParty(party, captured);
    }
}
