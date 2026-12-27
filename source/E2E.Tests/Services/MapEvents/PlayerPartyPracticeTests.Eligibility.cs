using Common.Util;
using GameInterface.Configuration;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MobilePartyAIs.Patches;
using GameInterface.Services.Villages.Interfaces;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;

namespace E2E.Tests.Services.MapEvents;

// Which two parties may start a practice battle, their attached parties included.
public partial class PlayerPartyPracticeTests
{
    [Fact]
    public void PracticeBattle_Eligibility_RefusesUnavailableParties()
    {
        var (_, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        AssignDistinctClans(initiatorPartyId, responderPartyId);
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        PracticeBattleRefusal Refusal() => StartRefusal(initiatorPartyId, responderPartyId);
        void AssertUnavailableWhile(string reason, Action begin, Action end)
            => AssertRefusedWhile(PracticeBattleRefusal.Unavailable, Refusal, reason, begin, end);
        Server.Call(() =>
        {
            Assert.Equal(PracticeBattleRefusal.None, Refusal());
            Assert.Equal(PracticeBattleRefusal.Unavailable, StartRefusal(initiatorPartyId, initiatorPartyId));
            WithModOptions(new ModOptionsData(), () => Assert.Equal(PracticeBattleRefusal.HostOff, Refusal()));

            var initiator = Server.GetRegisteredObject<PartyBase>(initiatorPartyId).MobileParty;
            var responder = Server.GetRegisteredObject<PartyBase>(responderPartyId).MobileParty;
            AssertUnavailableWhile("the initiator is protected from attacks",
                () => DefaultMobilePartyAIModelPatches.PreventAttacksUntil(initiator, responder,
                    Campaign.Current.MapTimeTracker.Now + CampaignTime.Hours(32)),
                () => DefaultMobilePartyAIModelPatches.RemoveAttackProtectionsForParty(initiator));
            AssertUnavailableWhile("the responder is in a settlement",
                () => responder.CurrentSettlement = Server.GetRegisteredObject<Settlement>(settlementId),
                () => responder.CurrentSettlement = null);
            AssertUnavailableWhile("the initiator is at sea",
                () => { using (new AllowedThread()) initiator.IsCurrentlyAtSea = true; },
                () => { using (new AllowedThread()) initiator.IsCurrentlyAtSea = false; });
            foreach (var (party, name) in new[] { (initiator, "initiator"), (responder, "responder") })
            {
                WithoutItsHero(party, () => Assert.Equal(PracticeBattleRefusal.Unavailable, Refusal()));
                AssertUnavailableWhile($"the {name} is wounded",
                    () => party.LeaderHero.HitPoints = 1,
                    () => party.LeaderHero.HitPoints = 100);
            }
        });
    }

    [Fact]
    public void PracticeBattle_Eligibility_RefusesAPartyInASiegeCamp_UntilItLeavesIt()
    {
        var (_, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        AssignDistinctClans(initiatorPartyId, responderPartyId);

        CreateSyncedSiege(GetMobilePartyId(Server, responderPartyId));

        Server.Call(() =>
        {
            Assert.Equal(PracticeBattleRefusal.Unavailable, StartRefusal(initiatorPartyId, responderPartyId));
            Assert.Equal(PracticeBattleRefusal.Unavailable, StartRefusal(responderPartyId, initiatorPartyId));
            using (new AllowedThread()) Server.GetRegisteredObject<PartyBase>(responderPartyId).MobileParty._besiegerCamp = null;
            Assert.Equal(PracticeBattleRefusal.None, StartRefusal(initiatorPartyId, responderPartyId));
        });
    }

    [Fact]
    public void PracticeBattle_Eligibility_RefusesAPartyInAnotherBattle()
    {
        var (_, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        AssignDistinctClans(initiatorPartyId, responderPartyId);
        Server.Call(() => Assert.Equal(PracticeBattleRefusal.None, StartRefusal(initiatorPartyId, responderPartyId)));

        CreateServerMapEvent(attackerId: GetMobilePartyId(Server, responderPartyId));

        Server.Call(() => Assert.Equal(PracticeBattleRefusal.Unavailable, StartRefusal(initiatorPartyId, responderPartyId)));
    }

    // Attached parties fight on their leader's side: none of them may be at war with the other side, or start a battle itself.
    [Fact]
    public void PracticeBattle_Eligibility_ChecksTheAttachedPartiesToo()
    {
        var (_, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        AssignDistinctClans(initiatorPartyId, responderPartyId);
        var aiMemberId = AttachAiFollower(GetMobilePartyId(Server, responderPartyId));
        var (_, playerMemberId) = CreatePlayerHeroParty("PracticeArmyMember");
        FollowLeader(GetMobilePartyId(Server, responderPartyId), playerMemberId);
        var enemyClanId = TestEnvironment.CreateRegisteredObject<Clan>();
        PracticeBattleRefusal Refusal() => StartRefusal(initiatorPartyId, responderPartyId);
        Server.Call(() =>
        {
            Assert.Equal(PracticeBattleRefusal.None, Refusal());
            var aiMember = Server.GetRegisteredObject<MobileParty>(aiMemberId);
            var playerMember = Server.GetRegisteredObject<MobileParty>(playerMemberId);
            // An army member starts none itself.
            Assert.Equal(PracticeBattleRefusal.Unavailable, Server.Resolve<IPracticeBattleRules>()
                .GetStartRefusal(playerMember.Party, Server.GetRegisteredObject<PartyBase>(initiatorPartyId)));

            var enemyClan = Server.GetRegisteredObject<Clan>(enemyClanId);
            VillageHostileFactionStanceHelper.ApplyWarStance(enemyClan, Server.GetRegisteredObject<PartyBase>(initiatorPartyId).MapFaction);
            foreach (var (member, name) in new[] { (aiMember, "AI"), (playerMember, "player") })
            {
                var clan = member.ActualClan;
                void JoinTheEnemy() => member.ActualClan = enemyClan;
                void LeaveTheEnemy() => member.ActualClan = clan;
                AssertRefusedWhile(PracticeBattleRefusal.AtWar, Refusal,
                    $"the responder's {name} member is at war with the initiator", JoinTheEnemy, LeaveTheEnemy);
                AssertRefusedWhile(PracticeBattleRefusal.AtWar, () => StartRefusal(responderPartyId, initiatorPartyId),
                    $"the initiator's {name} member is at war with the responder", JoinTheEnemy, LeaveTheEnemy);
            }
        }, MapEventDisabledMethods);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PracticeBattle_Eligibility_RefusesAWarThatOnlyOneSideLists(bool doesTheInitiatorListIt)
    {
        var (_, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var (initiatorClanId, responderClanId) = AssignDistinctClans(initiatorPartyId, responderPartyId);
        Server.Call(() =>
        {
            Assert.Equal(PracticeBattleRefusal.None, StartRefusal(initiatorPartyId, responderPartyId));
            var initiatorClan = Server.GetRegisteredObject<Clan>(initiatorClanId);
            var responderClan = Server.GetRegisteredObject<Clan>(responderClanId);
            var (listingClan, otherClan) = doesTheInitiatorListIt ? (initiatorClan, responderClan) : (responderClan, initiatorClan);
            listingClan._factionsAtWarWith ??= new MBList<IFaction>();
            listingClan._factionsAtWarWith.Add(otherClan);
            Assert.False(FactionManager.IsAtWarAgainstFaction(initiatorClan, responderClan));

            Assert.Equal(PracticeBattleRefusal.AtWar, StartRefusal(initiatorPartyId, responderPartyId));
        });
    }

    // Call inside Server.Call.
    private PracticeBattleRefusal StartRefusal(string initiatorPartyId, string responderPartyId) => Server.Resolve<IPracticeBattleRules>()
        .GetStartRefusal(Server.GetRegisteredObject<PartyBase>(initiatorPartyId), Server.GetRegisteredObject<PartyBase>(responderPartyId));

    private static void AssertRefusedWhile(PracticeBattleRefusal expected, Func<PracticeBattleRefusal> refusal, string reason,
        Action begin, Action end)
    {
        begin();
        try
        {
            var actual = refusal();
            Assert.True(actual == expected, $"Expected {expected} while {reason}, but got {actual}.");
        }
        finally
        {
            end();
        }
        Assert.True(refusal() == PracticeBattleRefusal.None, $"Still refused once this is over: {reason}.");
    }
}
