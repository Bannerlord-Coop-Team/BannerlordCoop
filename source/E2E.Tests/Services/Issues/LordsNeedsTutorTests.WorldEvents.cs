using Common.Util;
using E2E.Tests.Util;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Quests.LordsNeedsTutor;
using GameInterface.Services.Players;
using GameInterface.Tests.Utils;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Extensions;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using Quest = TaleWorlds.CampaignSystem.Issues.LordsNeedsTutorIssueBehavior.LordsNeedsTutorIssueQuest;

namespace E2E.Tests.Services.Issues;

public sealed partial class LordsNeedsTutorTests
{
    private string CreateAnotherQuest()
    {
        var secondGiver = environment.CreateRegisteredObject<Hero>();
        var secondPupil = environment.CreateRegisteredObject<Hero>();
        foreach (var instance in Instances)
            instance.Call(() =>
            {
                using var allowed = new AllowedThread();
                SetUpTutorHeroes(Get<Hero>(instance, secondGiver), Get<Hero>(instance, secondPupil), Get<Settlement>(instance, settlementId));
            });
        Server.Call(() => CreateIssue(Get<Hero>(Server, secondGiver), Get<Hero>(Server, secondPupil)));
        return secondGiver;
    }

    private string AcceptObserversQuest()
    {
        var secondGiver = CreateAnotherQuest();
        QuestScenario.AcceptIssue(Observer, secondGiver);
        Observer.Call(() => QuestOf(Observer, secondGiver).QuestAcceptedConsequences());
        return secondGiver;
    }

    private void Kill(string heroId, int? killerPlayer = null)
    {
        Server.Call(() =>
        {
            using var nativeState = new NativeHeroStateScope();
            // An execution from a party screen runs on the server as the executing player.
            using var scope = killerPlayer is int i
                ? new MainHeroSubstitutionScope(Get<Hero>(Server, heroIds[i]), Get<MobileParty>(Server, partyIds[i]))
                : null;
            KillCharacterAction.ApplyByMurder(Get<Hero>(Server, heroId), showNotification: false);
        });
        Server.Call(() => Assert.False(Get<Hero>(Server, heroId).IsAlive));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GiverDeathCancelsOnlyItsQuestAndReturnsThePupil(bool observerKills)
    {
        Accept();
        var secondGiverId = AcceptObserversQuest();
        // A clan leader's death can make the pupil the new leader, which is the separate leader flow.
        var leaderId = environment.CreateRegisteredObject<Hero>();
        foreach (var instance in Instances)
            instance.Call(() =>
            {
                using (new AllowedThread())
                {
                    var giver = Get<Hero>(instance, giverId);
                    var leader = Get<Hero>(instance, leaderId);
                    leader.Clan = giver.Clan;
                    giver.Clan.SetLeader(leader);
                }
            });
        Kill(giverId, observerKills ? 1 : null);
        AssertOnlyOwnerQuestEnded(IssueOutcome.QuestCancel, secondGiverId);
        AssertEndingJournal("rTvWdMXF");
    }

    [Theory]
    [InlineData(DeclareWarAction.DeclareWarDetail.CausedByRebellion, IssueOutcome.QuestCancel)]
    [InlineData(DeclareWarAction.DeclareWarDetail.CausedByPlayerHostility, IssueOutcome.QuestFail)]
    public void WarEndsOnlyTheAffectedOwnersQuest(DeclareWarAction.DeclareWarDetail cause, IssueOutcome expected)
    {
        Accept();
        var secondGiverId = AcceptObserversQuest();
        Server.Call(() =>
        {
            var owner = Get<Hero>(Server, heroIds[0]);
            var giver = Get<Hero>(Server, giverId);
            DeclareWarAction.ApplyInternal(giver.MapFaction, owner.MapFaction, cause);
        });
        AssertOnlyOwnerQuestEnded(expected, secondGiverId);
    }

    [Fact]
    public void SuccessionEndsOnlyTheOutgoingOwnersQuest()
    {
        Accept();
        var secondGiverId = AcceptObserversQuest();
        Server.Call(() => Server.Resolve<IIssueCancellationCoordinator>().CancelForPlayerDeath(
            Controller(0), Get<Hero>(Server, heroIds[0]), Get<MobileParty>(Server, partyIds[0])));
        AssertOnlyOwnerQuestEnded(IssueOutcome.QuestCancel, secondGiverId);
    }

    [Fact]
    public void FinalizationReleasesThePupilInsideAnotherPlayersScope()
    {
        Accept();

        Server.Call(() =>
        {
            var observer = Get<Hero>(Server, heroIds[1]);
            using var scope = new MainHeroSubstitutionScope(observer, Get<MobileParty>(Server, partyIds[1]));
            QuestOf(Server).CompleteQuestWithCancel();
            Assert.Same(observer, Hero.MainHero);
        });
        environment.FlushCoalescer();

        Assert.Equal(IssueOutcome.QuestCancel, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        foreach (var instance in Instances)
            instance.Call(() => AssertPupilReleased(instance));
    }

    [Fact]
    public void JoiningAHostileKingdomEndsOnlyTheJoiningOwnersQuest()
    {
        Accept();
        var secondGiverId = AcceptObserversQuest();
        var kingdomId = environment.CreateRegisteredObject<Kingdom>();
        Server.Call(() =>
        {
            var ownerClan = Get<Hero>(Server, heroIds[0]).Clan;
            var kingdom = Get<Kingdom>(Server, kingdomId);
            FactionManager.DeclareWar(Get<Hero>(Server, giverId).MapFaction, kingdom);
            ChangeKingdomAction.ApplyByJoinToKingdom(ownerClan, kingdom, showNotification: false);
            Assert.Same(kingdom, ownerClan.Kingdom);
        });
        AssertOnlyOwnerQuestEnded(IssueOutcome.QuestCancel, secondGiverId);
    }

    [Fact]
    public void ResettingTheOwnersCompanionLimitPerkEndsOnlyTheirQuest()
    {
        Accept();
        var secondGiverId = AcceptObserversQuest();
        const string perkId = "TutorTestCompanionLimitPerk";
        foreach (var instance in Instances)
            instance.Call(() => Assert.True(instance.ObjectManager.AddExisting(perkId, DefaultPerks.Leadership.WePledgeOurSwords)));
        var companionsToRecruit = 0;
        Server.Call(() =>
        {
            var owner = Get<Hero>(Server, heroIds[0]);
            var baseLimit = owner.Clan.CompanionLimit;
            owner.SetPerkValueInternal(DefaultPerks.Leadership.WePledgeOurSwords, true);
            Assert.True(owner.Clan.CompanionLimit > baseLimit);
            companionsToRecruit = owner.Clan.CompanionLimit - owner.Clan.Companions.Count;
        });
        var recruitIds = Enumerable.Range(0, companionsToRecruit).Select(_ => environment.CreateRegisteredObject<Hero>()).ToArray();
        Server.Call(() =>
        {
            var owner = Get<Hero>(Server, heroIds[0]);
            foreach (var id in recruitIds) AddCompanionAction.Apply(owner.Clan, Get<Hero>(Server, id));
            Assert.Equal(owner.Clan.CompanionLimit, owner.Clan.Companions.Count);
            Assert.True(QuestOf(Server).IsOngoing);
            owner.SetPerkValueInternal(DefaultPerks.Leadership.WePledgeOurSwords, false);
        });
        AssertOnlyOwnerQuestEnded(IssueOutcome.QuestCancel, secondGiverId);
    }

    private void AssertOnlyOwnerQuestEnded(IssueOutcome expected, string secondGiverId)
    {
        environment.FlushCoalescer();
        Assert.Equal(expected, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        foreach (var instance in Instances)
            instance.Call(() =>
            {
                Assert.Null(Get<Hero>(instance, giverId).Issue);
                AssertPupilReleased(instance);
                Assert.Same(Get<Hero>(instance, giverId).Clan, Get<Hero>(instance, pupilId).Clan);
                var otherIssue = Get<Hero>(instance, secondGiverId).Issue;
                Assert.NotNull(otherIssue);
                if (instance == Owner) Assert.Null(otherIssue.IssueQuest);
                else Assert.True(otherIssue.IssueQuest.IsOngoing);
            });
    }

    [Fact]
    public void CoercionOfTheGiversVillageFailsTheActingQuestOwnersAgreement()
    {
        Accept();
        var secondGiverId = AcceptObserversQuest();
        CoerceGiversVillage(partyIds[0], expectedGiverPowerChange: -10, expectedOwnerRelationChange: -5);

        AssertOnlyOwnerQuestEnded(IssueOutcome.QuestFail, secondGiverId);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkTutorReward>());
    }

    [Fact]
    public void CoercionByAnotherPlayerLeavesTheGiversAgreementRunning()
    {
        Accept();
        var secondGiverId = AcceptObserversQuest();
        CoerceGiversVillage(partyIds[1], expectedGiverPowerChange: 0, expectedOwnerRelationChange: 0);
        environment.FlushCoalescer();

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
        foreach (var instance in Instances)
            instance.Call(() =>
            {
                Assert.NotNull(Get<Hero>(instance, giverId).Issue);
                var pupil = Get<Hero>(instance, pupilId);
                var ownerParty = Get<MobileParty>(instance, partyIds[0]);
                Assert.Same(ownerParty.ActualClan, pupil.CompanionOf);
                Assert.Equal(1, ownerParty.MemberRoster.GetTroopCount(pupil.CharacterObject));
            });
        Owner.Call(() => Assert.True(QuestOf(Owner).IsOngoing));
        Observer.Call(() => Assert.True(QuestOf(Observer, secondGiverId).IsOngoing));
        Server.Call(() =>
        {
            Assert.True(QuestOf(Server).IsOngoing);
            Assert.True(QuestOf(Server, secondGiverId).IsOngoing);
        });
    }

    private void CoerceGiversVillage(string attackerPartyId, float expectedGiverPowerChange, int expectedOwnerRelationChange)
    {
        var map = PrepareCoercionEncounter();

        Server.Call(() =>
        {
            var giver = Get<Hero>(Server, giverId);
            var owner = Get<Hero>(Server, heroIds[0]);
            var observer = Get<Hero>(Server, heroIds[1]);
            var villageSettlement = Get<Settlement>(Server, settlementId);
            var power = giver.Power;
            var relation = owner.GetRelation(giver);
            var otherRelation = observer.GetRelation(giver);
            var attacker = Get<MobileParty>(Server, attackerPartyId);
            CampaignEventDispatcher.Instance.OnMapEventStarted(map, attacker.Party, villageSettlement.Party);
            Assert.Equal(power + expectedGiverPowerChange, giver.Power);
            Assert.Equal(relation + expectedOwnerRelationChange, owner.GetRelation(giver));
            Assert.Equal(otherRelation, observer.GetRelation(giver));
        });
    }

    private MapEvent PrepareCoercionEncounter()
    {
        var villageId = environment.CreateRegisteredObject<Village>();
        var boundId = environment.CreateRegisteredObject<Settlement>();
        var townId = environment.CreateRegisteredObject<Town>();
        MapEvent map = null!;
        Server.Call(() =>
        {
            using var setup = new AllowedThread();
            var giver = Get<Hero>(Server, giverId);
            var villageSettlement = Get<Settlement>(Server, settlementId);
            var village = Get<Village>(Server, villageId);
            var bound = Get<Settlement>(Server, boundId);
            var town = Get<Town>(Server, townId);
            bound.SetSettlementComponent(town);
            town.OwnerClan = giver.Clan;
            villageSettlement.SetSettlementComponent(village);
            villageSettlement.Village = village;
            village.Bound = bound;
            if (!giver.Clan.AliveLords.Contains(giver)) giver.Clan._aliveLordsCache.Add(giver);
            giver._power = 50f;
            map = new MapEvent();
            map.SetBattleType(MapEvent.BattleTypes.IsForcingSupplies);
            map.SetMapEventSettlement(villageSettlement);
        });
        return map;
    }

    [Fact]
    public void RejoinDialogueAddsOnlyTheOwnersPupilOnce()
    {
        Accept();
        var secondGiverId = AcceptObserversQuest();
        Owner.Call(() => QuestOf(Owner).FirstConversationEndConsequence());
        Server.Call(() =>
        {
            var pupil = Get<Hero>(Server, pupilId);
            Get<MobileParty>(Server, partyIds[0]).MemberRoster.AddToCounts(pupil.CharacterObject, -1);
            using (new AllowedThread()) pupil.StayingInSettlement = Get<Settlement>(Server, settlementId);
        });
        environment.FlushCoalescer();
        Owner.Call(() =>
        {
            var quest = QuestOf(Owner);
            var rejoin = Assert.Single(quest.GetYoungHeroSecondDialogFlow().Lines, line => line.Text.GetID() == "0coOJAvg");
            Assert.NotNull(rejoin.ConsequenceDelegate);
            var roster = Get<MobileParty>(Owner, partyIds[0]).MemberRoster;
            Assert.Equal(0, roster.GetTroopCount(quest._youngHero.CharacterObject));
            rejoin.ConsequenceDelegate();
            rejoin.ConsequenceDelegate();
            Assert.Equal(0, roster.GetTroopCount(quest._youngHero.CharacterObject));
        });
        environment.FlushCoalescer();
        Assert.Equal(2, Owner.NetworkSentMessages.GetMessages<RequestQuestBranch>()
            .Count(request => request.Proof == (byte)LordsNeedsTutorBranch.Rejoin));
        Owner.Call(() => Assert.Equal(1, Get<MobileParty>(Owner, partyIds[0]).MemberRoster
            .GetTroopCount(Get<Hero>(Owner, pupilId).CharacterObject)));
        Server.Call(() =>
        {
            var pupil = Get<Hero>(Server, pupilId);
            Assert.Equal(1, Get<MobileParty>(Server, partyIds[0]).MemberRoster.GetTroopCount(pupil.CharacterObject));
            Assert.Equal(0, Get<MobileParty>(Server, partyIds[1]).MemberRoster.GetTroopCount(pupil.CharacterObject));
            Assert.True(QuestOf(Server, secondGiverId).IsOngoing);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CaptureEventRequestsEscapeOnlyForThePupilWhoseOwnerWasCaptured(bool ownerCaptured)
    {
        Accept();
        var secondGiverId = AcceptObserversQuest();
        using var escape = new MethodCallRecorder(AccessTools.Method(typeof(EndCaptivityAction), nameof(EndCaptivityAction.ApplyInternal)));
        Server.Call(() =>
        {
            var quests = new[] { QuestOf(Server), QuestOf(Server, secondGiverId) };
            var capturedIndex = ownerCaptured ? 0 : 1;
            var otherIndex = 1 - capturedIndex;
            var captured = Get<Hero>(Server, heroIds[capturedIndex]);
            PrepareBattleForCapture(quests, captured);
            var capturedQuest = quests[capturedIndex];
            var otherQuest = quests[otherIndex];
            var capturedJournalCount = capturedQuest.JournalEntries.Count;
            var otherJournalCount = otherQuest.JournalEntries.Count;
            CampaignEventDispatcher.Instance.OnHeroPrisonerTaken(Get<MobileParty>(Server, partyIds[otherIndex]).Party, captured);
            Assert.Equal(capturedJournalCount + 1, capturedQuest.JournalEntries.Count);
            Assert.Equal(otherJournalCount, otherQuest.JournalEntries.Count);
        });
        Assert.Equal(1, escape.CountFor(Server));
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
    }

    private void PrepareBattleForCapture(Quest[] quests, Hero captured)
    {
        using var setup = new AllowedThread();
        var map = new MapEvent();
        for (var i = 0; i < quests.Length; i++)
        {
            var party = Get<MobileParty>(Server, partyIds[i]);
            var side = new MapEventSide(map, i == 0 ? BattleSideEnum.Defender : BattleSideEnum.Attacker, party.Party);
            side._battleParties.Add(new MapEventParty(party.Party));
            party.Party._mapEventSide = side;
            var pupil = quests[i]._youngHero;
            Assert.True(pupil.IsPlayerCompanion);
            Assert.True(side.Parties.Single().Troops.FindIndexOfCharacter(pupil.CharacterObject).IsValid);
        }
        // Native capture removes the hero from their party before it raises the event.
        captured.PartyBelongedTo.MemberRoster.AddToCounts(captured.CharacterObject, -1);
        Assert.Null(captured.PartyBelongedTo);
    }
}
