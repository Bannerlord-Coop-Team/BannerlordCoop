using Common.Commands;
using E2E.Tests.Services.MapEvents;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.ObjectSystem;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.SiegeEvents;

/// <summary>
/// <c>coop.debug.siege.capture</c> finalizes a real AI siege assault on the server. The capturer enters
/// once the battle releases it, so vanilla's garrison logic clears
/// <c>GarrisonTroopsCampaignBehavior._newlyConqueredFortification</c>.
/// </summary>
public class SiegeCaptureEntryTests : MapEventTestBase
{
    public SiegeCaptureEntryTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData(false)]
    // A throw after the capture skips every FinalizeEventAux postfix, and Finalizer_FinalizeEventAux releases the parties
    [InlineData(true)]
    public void CaptureCommand_EntersAiCapturerAndClearsNewlyConqueredFortification(bool finalizeThrowsAfterCapture)
    {
        var capturerId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var townId = TestEnvironment.CreateRegisteredObject<Town>();
        var previousOwnerId = TestEnvironment.CreateRegisteredObject<Hero>();

        foreach (var client in Clients)
        {
            client.Call(() => client.GetRegisteredObject<Settlement>(settlementId)
                .SetSettlementComponent(client.GetRegisteredObject<Town>(townId)));
        }

        var disabledMethods = BattleResultDisabledMethods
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

        Server.Call(() =>
        {
            EnsureEncounterModel();
            var capturer = Server.GetRegisteredObject<MobileParty>(capturerId);
            var settlement = Server.GetRegisteredObject<Settlement>(settlementId);
            var town = Server.GetRegisteredObject<Town>(townId);
            var previousOwner = Server.GetRegisteredObject<Hero>(previousOwnerId);
            previousOwner.Clan.SetLeader(previousOwner);
            settlement.SetSettlementComponent(town);
            town.OwnerClan = previousOwner.Clan;
            // The diplomacy manager uses faction ids to look up the stance.
            capturer.ActualClan.Id = new MBGUID(1);
            previousOwner.Clan.Id = new MBGUID(2);
            FactionManager.DeclareWar(capturer.MapFaction, settlement.MapFaction);

            CreateReplicableSiegeEvent(settlement, capturer);

            var garrisons = new GarrisonTroopsCampaignBehavior();
            MapEvent? assault = null;
            Settlement? conqueredAfterCapture = null;
            Settlement? enteredEarly = null;
            CampaignEvents.OnSettlementOwnerChangedEvent.AddNonSerializedListener(garrisons, garrisons.OnSettlementOwnerChanged);
            CampaignEvents.SettlementEntered.AddNonSerializedListener(garrisons, garrisons.OnSettlementEntered);
            // What KingdomManager.SiegeCompleted does for the capture, without the campaign's kingdom and army state
            CampaignEvents.SiegeCompletedEvent.AddNonSerializedListener(this, (Settlement captured, MobileParty party, bool won, MapEvent.BattleTypes _) =>
            {
                if (!won) return;
                // RemoveAllSiegeParties empties the camp, which the disabled leave cascade would otherwise do
                party.BesiegerCamp = null;
                captured.SiegeEvent.BesiegerCamp._besiegerParties.Clear();
                ChangeOwnerOfSettlementAction.ApplyBySiege(party.LeaderHero, party.LeaderHero, captured);
                conqueredAfterCapture = garrisons._newlyConqueredFortification;
                EnterSettlementAction.ApplyForParty(party, captured);
                enteredEarly = party.CurrentSettlement;
            });
            // The command finalizes before returning. Register last so this sees the assault before the stub.
            var assaultListener = new object();
            CampaignEvents.SiegeCompletedEvent.AddNonSerializedListener(assaultListener, (_, party, won, _) =>
            {
                if (won)
                    assault = party.MapEvent;
            });
            bool threwAfterCapture = false;
            if (finalizeThrowsAfterCapture)
            {
                CampaignEvents.AfterSiegeCompletedEvent.AddNonSerializedListener(this, (Settlement captured, MobileParty party, bool won, MapEvent.BattleTypes _) =>
                {
                    threwAfterCapture = true;
                    throw new InvalidOperationException("A listener failed after the capture");
                });
            }
            bool gameStarted = Campaign.Current.GameStarted;
            // GarrisonTroopsCampaignBehavior.OnSettlementEntered returns early until the game has started
            Campaign.Current.GameStarted = true;
            try
            {
                var result = Server.Resolve<ICoopCommandRegistry>().ProcessCommand("coop.debug.siege.capture",
                    new CoopCommandArgsFactory().FromValues(new[] { settlementId }));

                Assert.True(result.Succeeded, result.Output);
                Assert.NotNull(assault);
                Assert.True(assault.IsSiegeAssault);
                Assert.Equal(BattleState.AttackerVictory, assault.BattleState);
                Assert.True(assault.IsFinalized);
                Assert.Equal(finalizeThrowsAfterCapture, threwAfterCapture);
                Assert.Same(settlement, conqueredAfterCapture);
                Assert.Null(enteredEarly);
                Assert.Same(settlement, capturer.CurrentSettlement);
                Assert.Null(garrisons._newlyConqueredFortification);
            }
            finally
            {
                Campaign.Current.GameStarted = gameStarted;
                CampaignEvents.OnSettlementOwnerChangedEvent.ClearListeners(garrisons);
                CampaignEvents.SettlementEntered.ClearListeners(garrisons);
                CampaignEvents.SiegeCompletedEvent.ClearListeners(assaultListener);
                CampaignEvents.SiegeCompletedEvent.ClearListeners(this);
                CampaignEvents.AfterSiegeCompletedEvent.ClearListeners(this);
            }
        }, disabledMethods);

        foreach (var client in Clients)
        {
            client.Call(() => Assert.Same(
                client.GetRegisteredObject<Settlement>(settlementId),
                client.GetRegisteredObject<MobileParty>(capturerId).CurrentSettlement));
        }
    }
}
