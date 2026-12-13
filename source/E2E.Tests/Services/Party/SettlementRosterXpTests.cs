using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Services.GameDebug.Messages;
using Helpers;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Party;

/// <summary>Settlement roster XP synchronization for garrison and dungeon withdrawals.</summary>
public class SettlementRosterXpTests : SyncTestBase
{
    private EnvironmentInstance Client => Clients.First();
    private TestNetworkRouter Router => Client.Resolve<TestNetworkRouter>();
    private PartyScreenLogic.TroopType type;
    private bool Prisoners => type == PartyScreenLogic.TroopType.Prisoner;
    private string troopId = null!;
    private string rosterId = null!;
    private string partyId = null!;
    private PartyScreenLogic logic = null!;

    public SettlementRosterXpTests(ITestOutputHelper output) : base(output)
    {
    }

    [Fact]
    public void StaleDungeonXp_WithdrawalWaitsForServerXp()
    {
        // #5143 had 245 conformity on the server but the client tried to take 14 * 279.
        CreateFixture(PartyScreenLogic.TroopType.Prisoner, count: 16, serverXp: 245);
        OpenScreen(clientXp: 3906);

        Client.Call(() =>
        {
            var troop = Client.GetRegisteredObject<CharacterObject>(troopId);
            var command = new PartyScreenLogic.PartyCommand();
            command.FillForTransferTroop(PartyScreenLogic.PartyRosterSide.Left, type, troop, 14, 0, -1);
            using (new AllowedThread())
                logic.AddCommand(command);
            Assert.Equal(16, Client.GetRegisteredObject<TroopRoster>(rosterId).GetTroopCount(troop));
            Assert.False(logic.IsDoneActive());
            Assert.True(logic.IsCancelActive());
            var notice = Assert.Single(Client.InternalMessages.GetMessages<SendInformationMessage>());
            Assert.Equal(logic.DoneReasonString, notice.Text);
            Assert.False(logic.DoneLogic(false));
        });

        DeliverReply();
        Withdraw(14);
        AssertBothSides(remaining: 2, moved: 14, xp: 245);
    }

    [Fact]
    public void StaleGarrisonXp_WithdrawalUsesServerXp()
    {
        CreateFixture(PartyScreenLogic.TroopType.Member, count: 1, serverXp: 100);
        OpenScreen(clientXp: 300);
        DeliverReply();
        Withdraw(1);
        AssertBothSides(remaining: 0, moved: 1, xp: 100);
    }

    [Fact]
    public void RefreshedDungeonXp_KeepsPrisonerRecruitable()
    {
        CreateFixture(PartyScreenLogic.TroopType.Prisoner, count: 2, serverXp: 279, hasPrisoner: true);
        OpenScreen(clientXp: 558);
        DeliverReply();
        Withdraw(2, recruit: true);
        AssertBothSides(remaining: 0, moved: 2, xp: 0, recruited: true);
    }

    [Fact]
    public void PendingRosterChanges_ArriveBeforeAbsoluteXp()
    {
        CreateFixture(PartyScreenLogic.TroopType.Prisoner, count: 16, serverXp: 245);
        // The client already shows 490 xp with another 245 still in flight.
        Server.Call(() => Server.GetRegisteredObject<TroopRoster>(rosterId)
            .AddToCounts(Server.GetRegisteredObject<CharacterObject>(troopId), 1, xpChange: 245));
        OpenScreen(clientXp: 490);
        DeliverReply();
        Withdraw(14);
        AssertBothSides(remaining: 3, moved: 14, xp: 490);
    }

    [Fact]
    public void FailedRosterRefresh_ReleasesDone()
    {
        CreateFixture(PartyScreenLogic.TroopType.Prisoner, count: 2, serverXp: 279, hasPrisoner: true);
        OpenScreen(clientXp: 558);
        // This makes the SetXp apply throw while the client refreshes recruitable prisoners.
        var model = new FailingRecruitmentModel();
        Client.Call(() =>
        {
            Assert.False(logic.IsDoneActive());
            Campaign.Current.Models.PrisonerRecruitmentCalculationModel = model;
        });

        DeliverReply();

        Assert.True(model.Called);
        Client.Call(() => Assert.True(logic.IsDoneActive()));
    }

    private sealed class FailingRecruitmentModel : DefaultPrisonerRecruitmentCalculationModel
    {
        public bool Called { get; private set; }

        public override int CalculateRecruitableNumber(PartyBase party, CharacterObject character)
        {
            Called = true;
            throw new InvalidOperationException("Failed to refresh recruitable prisoners.");
        }
    }

    private void CreateFixture(PartyScreenLogic.TroopType troopType, int count, int serverXp, bool hasPrisoner = false)
    {
        type = troopType;
        XpCapModels.Install(Server);
        XpCapModels.Install(Client);
        var player = CreatePlayer(Client, "garrison-owner");
        partyId = player.MobilePartyId;
        troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var targetId = TestEnvironment.CreateRegisteredObject<CharacterObject>();

        // Upgrade targets aren't synced and the client uses them to cap incoming xp.
        Client.Call(() => Client.GetRegisteredObject<CharacterObject>(troopId).UpgradeTargets =
            new[] { Client.GetRegisteredObject<CharacterObject>(targetId) });
        Server.Call(() =>
        {
            var settlement = GameObjectCreator.CreateInitializedObject<Settlement>();
            var town = GameObjectCreator.CreateInitializedObject<Town>();
            settlement.SetSettlementComponent(town);
            town.OwnerClan = Server.GetRegisteredObject<Clan>(player.ClanId);
            var source = Prisoners
                ? settlement.Party.PrisonRoster
                : GarrisonPartyComponent.CreateGarrisonParty("garrison", settlement).MemberRoster;
            var troop = Server.GetRegisteredObject<CharacterObject>(troopId);
            troop.Level = Prisoners ? 11 : 6;
            var target = Server.GetRegisteredObject<CharacterObject>(targetId);
            target.Level = 11;
            troop.UpgradeTargets = new[] { target };
            source.AddToCounts(troop, count, xpChange: serverXp);
            // The screen tracks recruitability for prisoner types already in the player's party.
            if (hasPrisoner) Server.GetRegisteredObject<MobileParty>(partyId).PrisonRoster.AddToCounts(troop, 1);
            Assert.True(Server.ObjectManager.TryGetId(source, out rosterId));
        });
        TestEnvironment.FlushCoalescer();

        Router.PauseLink(Server.NetPeer, Client.NetPeer);
    }

    private void OpenScreen(int clientXp)
    {
        var mode = Prisoners ? PartyScreenHelper.PartyScreenMode.PrisonerManage : PartyScreenHelper.PartyScreenMode.TroopsManage;
        Client.Call(() =>
        {
            var source = Client.GetRegisteredObject<TroopRoster>(rosterId);
            var party = Client.GetRegisteredObject<MobileParty>(partyId);
            var troop = Client.GetRegisteredObject<CharacterObject>(troopId);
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
                LeftOwnerParty = Prisoners ? null : source.OwnerParty,
                LeftMemberRoster = Prisoners ? TroopRoster.CreateDummyTroopRoster() : source,
                LeftPrisonerRoster = Prisoners ? source : source.OwnerParty.PrisonRoster,
                RightOwnerParty = party.Party,
                RightMemberRoster = party.MemberRoster,
                RightPrisonerRoster = party.PrisonRoster,
                PartyScreenMode = mode,
                PartyPresentationDoneButtonDelegate = (_, _, _, _, _, _, _, _, _) => true,
            });
        });
        TestEnvironment.PumpAndFlush();
    }

    private void DeliverReply()
    {
        Router.ResumeLink(Server.NetPeer, Client.NetPeer);
        Router.DrainReady();
        TestEnvironment.PumpAndFlush();
    }

    private void Withdraw(int moved, bool recruit = false)
    {
        Client.Call(() =>
        {
            Assert.True(logic.IsDoneActive());
            var troop = Client.GetRegisteredObject<CharacterObject>(troopId);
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
    }

    private void AssertBothSides(int remaining, int moved, int xp, bool recruited = false)
    {
        foreach (var instance in new[] { Server, Client })
        {
            instance.Call(() =>
            {
                var source = instance.GetRegisteredObject<TroopRoster>(rosterId);
                var party = instance.GetRegisteredObject<MobileParty>(partyId);
                var destination = Prisoners ? party.PrisonRoster : party.MemberRoster;
                var troop = instance.GetRegisteredObject<CharacterObject>(troopId);
                Assert.Equal(remaining, source.GetTroopCount(troop));
                Assert.Equal(0, source.GetElementXp(troop));
                Assert.Equal(moved, destination.GetTroopCount(troop));
                Assert.Equal(xp, destination.GetElementXp(troop));
                if (recruited) Assert.Equal(1, party.MemberRoster.GetTroopCount(troop));
            });
        }
    }
}
