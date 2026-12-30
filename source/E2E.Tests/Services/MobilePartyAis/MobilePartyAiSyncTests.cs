using E2E.Tests.Util;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using Xunit.Abstractions;

namespace E2E.Tests.Services.MobilePartyAis
{
    public class MobilePartyAiTest : SyncTestBase
    {
        private string _aiId;
        private string _secondPartyId;

        public MobilePartyAiTest(ITestOutputHelper output) : base(output)
        {
            _aiId = TestEnvironment.CreateRegisteredObject<MobilePartyAi>();
            _secondPartyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        }

        [Fact]
        public void FleeingPartyEntersSettlement_ObserverSeesAiDisabledUntilTheHoldExpires()
        {
            var observer = Clients.First();
            var cultureId = TestEnvironment.CreateRegisteredObject<CultureObject>();
            var (settlementId, _) = KingdomTestSetup.CreateFief(TestEnvironment, _secondPartyId, cultureId);
            Server.Call(() =>
            {
                var party = Server.GetRegisteredObject<MobileParty>(_secondPartyId);
                // Keep the flee order server-side so the observer can't start its own hold when it replays entry.
                party._defaultBehavior = AiBehavior.FleeToGate;
                EnterSettlementAction.ApplyForParty(party, Server.GetRegisteredObject<Settlement>(settlementId));
                Assert.True(party.Ai.IsDisabled);
            });
            TestEnvironment.PumpAndFlush();
            observer.Call(() => Assert.True(observer.GetRegisteredObject<MobileParty>(_secondPartyId).Ai.IsDisabled));

            Server.Call(() =>
            {
                var ai = Server.GetRegisteredObject<MobileParty>(_secondPartyId).Ai;
                Campaign.Current.MapTimeTracker.Tick((float)CampaignTime.Hours(6).ToSeconds);
                Assert.True(ai.EnableAgainAtHourIsPast());
                ai.TickInternal();
                Assert.False(ai.IsDisabled);
            });

            TestEnvironment.PumpAndFlush();
            observer.Call(() => Assert.False(observer.GetRegisteredObject<MobileParty>(_secondPartyId).Ai.IsDisabled));
        }

        [Fact]
        public void Server_MobilePartyAi_Fields()
        {
            // Required as mobileParty Ai comes with a predefined mobile party
            var mobilePartyAi = TestEnvironment.Server.GetRegisteredObject<MobilePartyAi>(_aiId);
            //Disabled: _mobileParty sync is disabled in MobilePartyAiSync.cs (readonly, done in lifetime handler)
            //TestEnvironment.AssertReferenceField<MobilePartyAi, MobileParty>(nameof(MobilePartyAi._mobileParty), referenceStringId: _secondPartyId, defaultValue: mobilePartyAi._mobileParty);
            TestEnvironment.AssertField<MobilePartyAi, bool>(nameof(MobilePartyAi._isDisabled), true);
        }
    }
}
