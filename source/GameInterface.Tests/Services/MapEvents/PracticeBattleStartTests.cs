using Common.Util;
using GameInterface.Configuration;
using GameInterface.CoopSessionData;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Initialization;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Stances;
using GameInterface.Tests.Bootstrap;
using Moq;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Library;
using Xunit;

namespace GameInterface.Tests.Services.MapEvents;

/// <summary>Who may start a practice battle, and what a start leaves behind when the battle can't be created.</summary>
public class PracticeBattleStartTests
{
    private readonly PartyBase initiator = CreateParty("initiator");
    private readonly PartyBase responder = CreateParty("responder");
    private readonly StubModOptions options = new() { IsEnabled = true };
    private readonly StubHostility hostility = new();
    private readonly StubBattleFactory factory = new();
    private readonly Mock<IMapEventInitializationBarrier> barrier = new();
    private readonly PracticeBattleRegistry registry = new();
    private readonly PracticeBattleHealth health = new(new CoopSessionProvider());

    // For the campaign time in a health record.
    public PracticeBattleStartTests() => GameBootStrap.Initialize();

    [Fact]
    public void Start_IsRefusedByTheOptionsOfItsOwnServer()
    {
        var turnedOff = CreateRules(new StubModOptions { IsEnabled = false });

        Assert.Equal(PracticeBattleRefusal.HostOff, turnedOff.GetStartRefusal(initiator, responder));
        Assert.Equal(PracticeBattleRefusal.None, CreateRules(options).GetStartRefusal(initiator, responder));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Start_IsRefusedWhenAnAttachedPartyIsAtWarWithTheOtherSide(bool initiatorSide)
    {
        var (leader, opponent) = initiatorSide ? (initiator, responder) : (responder, initiator);
        var member = CreateParty("member");
        member.MobileParty._attachedTo = leader.MobileParty;
        leader.MobileParty._attachedParties.Add(member.MobileParty);

        hostility.Enemies = (member, leader);
        Assert.Equal(PracticeBattleRefusal.None, CreateRules(options).GetStartRefusal(initiator, responder));

        hostility.Enemies = (member, opponent);
        Assert.Equal(PracticeBattleRefusal.AtWar, CreateRules(options).GetStartRefusal(initiator, responder));
    }

    [Fact]
    public void Start_IsRefusedWhenTheFactoryCannotCreateTheBattle()
    {
        factory.IsAvailable = false;

        Assert.Equal(PracticeBattleRefusal.Unavailable, CreateRules(options).GetStartRefusal(initiator, responder));
    }

    [Fact]
    public void Start_AfterTheHostTurnedItOff_NeverAsksForABattle()
    {
        var turnedOff = CreateRules(new StubModOptions { IsEnabled = false });

        Assert.Null(CreateService(turnedOff).Start(initiator, responder));

        Assert.False(factory.WasAsked);
    }

    [Fact]
    public void Start_OfABattleThatCouldNotBeRegistered_FailsBeforeItsPartiesJoin()
    {
        barrier.Setup(states => states.IsPending(factory.Battle)).Returns(false);

        Assert.Null(CreateService(CreateRules(options)).Start(initiator, responder));

        Assert.True(factory.WasAsked);
        Assert.False(factory.HasPartiesJoined);
        Assert.False(registry.IsPractice(factory.Battle));
    }

    [Theory]
    [InlineData(true, "battle")]
    [InlineData(false, null)]
    public void Start_ReturnsTheBattleOnlyOnceItIsCommitted(bool isCommitted, string? expectedId)
    {
        barrier.Setup(states => states.IsPending(factory.Battle)).Returns(true);
        barrier.Setup(states => states.IsCommitted(factory.Battle)).Returns(isCommitted);

        Assert.Equal(expectedId, CreateService(CreateRules(options)).Start(initiator, responder));

        Assert.True(factory.HasPartiesJoined);
        Assert.True(registry.IsPractice(factory.Battle));
    }

    [Fact]
    public void Start_ThatThrowsAfterTheHealthWasRecorded_ReturnsNothingAndDropsTheRecords()
    {
        barrier.Setup(states => states.IsPending(factory.Battle)).Returns(true);
        var wereBothRecorded = false;
        factory.Joining = () =>
        {
            health.Remember(initiator, factory.Battle);
            health.Remember(responder, factory.Battle);
            wereBothRecorded = health.HasRecord(initiator) && health.HasRecord(responder);
            throw new InvalidOperationException("Stubbed failure");
        };

        Assert.Null(CreateService(CreateRules(options)).Start(initiator, responder));

        Assert.True(wereBothRecorded);
        Assert.False(health.HasRecord(initiator));
        Assert.False(health.HasRecord(responder));
    }

    private PracticeBattleRules CreateRules(ILiveModOptions modOptions)
        => new(modOptions, Mock.Of<IPlayerManager>(), hostility, factory, barrier.Object, registry);

    private PracticeBattleService CreateService(PracticeBattleRules rules)
    {
        var objectManager = new Mock<IObjectManager>();
        var battleId = "battle";
        objectManager.Setup(objects => objects.TryGetIdWithLogging(factory.Battle, out battleId)).Returns(true);
        return new(objectManager.Object, rules, factory, barrier.Object, registry, health);
    }

    private static PartyBase CreateParty(string id)
    {
        var mobileParty = ObjectHelper.SkipConstructor<MobileParty>();
        var party = ObjectHelper.SkipConstructor<PartyBase>();
        mobileParty.StringId = id;
        mobileParty._attachedParties = new MBList<MobileParty>();
        mobileParty.Party = party;
        party.MobileParty = mobileParty;
        party.MemberRoster = new TroopRoster();
        return party;
    }

    /// <summary>A host who turned practice battles on or off.</summary>
    private sealed class StubModOptions : ILiveModOptions
    {
        public bool IsEnabled { get; init; }
        public ModOptions Current => new(new ModOptionsData { PracticeBattlesEnabled = IsEnabled });
    }

    /// <summary>Two parties are at war, everyone else is at peace.</summary>
    private sealed class StubHostility : IFactionHostility
    {
        public (PartyBase, PartyBase)? Enemies { get; set; }

        public bool AreHostile(PartyBase party1, PartyBase party2) => Enemies == (party1, party2) || Enemies == (party2, party1);
        public bool AreHostile(IFaction faction1, IFaction faction2) => throw new NotSupportedException();
        public IFaction GetMapFaction(PartyBase party) => throw new NotSupportedException();
    }

    /// <summary>Lets its one battle be marked before the parties join it, like the real factory.</summary>
    private sealed class StubBattleFactory : IFieldBattleFactory
    {
        public MapEvent Battle { get; } = ObjectHelper.SkipConstructor<MapEvent>();
        public bool IsAvailable { get; set; } = true;
        public Action? Joining { get; set; }
        public bool WasAsked { get; private set; }
        public bool HasPartiesJoined { get; private set; }

        public bool CanCreate(PartyBase attacker, PartyBase defender) => IsAvailable;

        public MapEvent Create(PartyBase attacker, PartyBase defender, Action<MapEvent> beforeInitialize)
        {
            WasAsked = true;
            beforeInitialize(Battle);
            HasPartiesJoined = true;
            Joining?.Invoke();
            return Battle;
        }
    }
}
