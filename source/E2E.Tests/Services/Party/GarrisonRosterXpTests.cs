using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Util;
using GameInterface.Services.GameDebug.Messages;
using Helpers;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Party;

/// <summary>Withdrawals from a garrison or dungeon whose local xp has drifted from the server.</summary>
public class GarrisonRosterXpTests : SyncTestBase
{
    public GarrisonRosterXpTests(ITestOutputHelper output) : base(output)
    {
    }

    [Theory]
    // #5143 had 245 conformity on the server but the client tried to take 14 * 279.
    [InlineData(PartyScreenLogic.TroopType.Prisoner, 16, 14, 245, 3906)]
    [InlineData(PartyScreenLogic.TroopType.Prisoner, 2, 2, 279, 558, true)]
    [InlineData(PartyScreenLogic.TroopType.Member, 1, 1, 100, 300)]
    [InlineData(PartyScreenLogic.TroopType.Member, 1, 1, 100, 100)]
    [InlineData(PartyScreenLogic.TroopType.Prisoner, 16, 14, 245, 490, false, 245)]
    public void Withdrawal_WaitsForTheServerXpAfterEarlierRosterChanges(
        PartyScreenLogic.TroopType type, int count, int moved, int serverXp, int clientXp,
        bool recruit = false, int queuedXp = 0)
    {
        bool prisoners = type == PartyScreenLogic.TroopType.Prisoner;
        var client = Clients.First();
        XpCapModels.Install(Server);
        XpCapModels.Install(client);
        var player = CreatePlayer(client, "garrison-owner");
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var targetId = TestEnvironment.CreateRegisteredObject<CharacterObject>();

        // Upgrade targets aren't synced and the client uses them to cap incoming xp.
        client.Call(() => client.GetRegisteredObject<CharacterObject>(troopId).UpgradeTargets =
            new[] { client.GetRegisteredObject<CharacterObject>(targetId) });
        string rosterId = null!;
        Server.Call(() =>
        {
            var settlement = GameObjectCreator.CreateInitializedObject<Settlement>();
            var town = GameObjectCreator.CreateInitializedObject<Town>();
            settlement.SetSettlementComponent(town);
            town.OwnerClan = Server.GetRegisteredObject<Clan>(player.ClanId);
            var source = prisoners
                ? settlement.Party.PrisonRoster
                : GarrisonPartyComponent.CreateGarrisonParty("garrison", settlement).MemberRoster;
            var troop = Server.GetRegisteredObject<CharacterObject>(troopId);
            troop.Level = prisoners ? 11 : 6;
            var target = Server.GetRegisteredObject<CharacterObject>(targetId);
            target.Level = 11;
            troop.UpgradeTargets = new[] { target };
            source.AddToCounts(troop, count, xpChange: serverXp);
            // The screen tracks recruitability for prisoner types already in the player's party.
            if (recruit) Server.GetRegisteredObject<MobileParty>(player.MobilePartyId).PrisonRoster.AddToCounts(troop, 1);
            Assert.True(Server.ObjectManager.TryGetId(source, out rosterId));
        });
        TestEnvironment.FlushCoalescer();

        var router = client.Resolve<TestNetworkRouter>();
        router.PauseLink(Server.NetPeer, client.NetPeer);
        if (queuedXp > 0)
        {
            // The server now has the same xp as the opening sample, but the client still has +245 in flight.
            Server.Call(() => Server.GetRegisteredObject<TroopRoster>(rosterId)
                .AddToCounts(Server.GetRegisteredObject<CharacterObject>(troopId), 1, xpChange: queuedXp));
            count++;
            serverXp += queuedXp;
        }

        var mode = prisoners ? PartyScreenHelper.PartyScreenMode.PrisonerManage : PartyScreenHelper.PartyScreenMode.TroopsManage;
        PartyScreenLogic logic = null!;
        client.Call(() =>
        {
            var source = client.GetRegisteredObject<TroopRoster>(rosterId);
            var party = client.GetRegisteredObject<MobileParty>(player.MobilePartyId);
            var troop = client.GetRegisteredObject<CharacterObject>(troopId);
            using (new AllowedThread())
                source.SetElementXp(source.FindIndexOfTroop(troop), clientXp);
            Assert.Equal(clientXp, source.GetElementXp(troop));

            logic = new PartyScreenLogic();
            var states = Game.Current.GameStateManager;
            var state = states.CreateState<PartyState>();
            state.PartyScreenMode = mode;
            state.PartyScreenLogic = logic;
            states._gameStates.Add(state);
            logic.Initialize(new PartyScreenLogicInitializationData
            {
                LeftOwnerParty = prisoners ? null : source.OwnerParty,
                LeftMemberRoster = prisoners ? TroopRoster.CreateDummyTroopRoster() : source,
                LeftPrisonerRoster = prisoners ? source : source.OwnerParty.PrisonRoster,
                RightOwnerParty = party.Party,
                RightMemberRoster = party.MemberRoster,
                RightPrisonerRoster = party.PrisonRoster,
                PartyScreenMode = mode,
                PartyPresentationDoneButtonDelegate = (_, _, _, _, _, _, _, _, _) => true,
            });
        });
        TestEnvironment.PumpAndFlush();

        if (queuedXp == 0)
        {
            client.Call(() =>
            {
                var troop = client.GetRegisteredObject<CharacterObject>(troopId);
                var command = new PartyScreenLogic.PartyCommand();
                command.FillForTransferTroop(PartyScreenLogic.PartyRosterSide.Left, type, troop, moved, 0, -1);
                using (new AllowedThread())
                    logic.AddCommand(command);
                Assert.Equal(count, client.GetRegisteredObject<TroopRoster>(rosterId).GetTroopCount(troop));
                Assert.False(logic.IsDoneActive());
                Assert.True(logic.IsCancelActive());
                var notice = Assert.Single(client.InternalMessages.GetMessages<SendInformationMessage>());
                Assert.Equal(logic.DoneReasonString, notice.Text);
                Assert.False(logic.DoneLogic(false));
            });
        }

        router.ResumeLink(Server.NetPeer, client.NetPeer);
        router.DrainReady();
        TestEnvironment.PumpAndFlush();

        client.Call(() =>
        {
            Assert.True(logic.IsDoneActive());
            var troop = client.GetRegisteredObject<CharacterObject>(troopId);
            var command = new PartyScreenLogic.PartyCommand();
            command.FillForTransferTroop(PartyScreenLogic.PartyRosterSide.Left, type, troop, moved, 0, -1);
            using (new AllowedThread())
            {
                logic.TransferTroop(command, false);
                logic.RemoveZeroCounts();
                if (recruit)
                {
                    Assert.Equal(1, logic.CurrentData.RightRecruitableData[troop]);
                    command.FillForRecruitTroop(PartyScreenLogic.PartyRosterSide.Right, type, troop, 1, -1);
                    logic.RecruitPrisoner(command);
                }
            }
            Assert.True(logic.DoneLogic(false));
        });
        TestEnvironment.PumpAndFlush();

        foreach (var instance in new[] { Server, client })
        {
            instance.Call(() =>
            {
                var source = instance.GetRegisteredObject<TroopRoster>(rosterId);
                var party = instance.GetRegisteredObject<MobileParty>(player.MobilePartyId);
                var destination = prisoners ? party.PrisonRoster : party.MemberRoster;
                var troop = instance.GetRegisteredObject<CharacterObject>(troopId);
                Assert.Equal(count - moved, source.GetTroopCount(troop));
                Assert.Equal(0, source.GetElementXp(troop));
                Assert.Equal(moved, destination.GetTroopCount(troop));
                Assert.Equal(recruit ? 0 : serverXp, destination.GetElementXp(troop));
                if (recruit) Assert.Equal(1, party.MemberRoster.GetTroopCount(troop));
            });
        }
    }
}
