using Common.Util;
using GameInterface.Configuration;
using GameInterface.CoopSessionData;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Initialization;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Stances;
using Moq;
using System;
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
    private readonly PracticeBattleHealth health = new(new CoopSessionProvider());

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
        var service = new PracticeBattleService(Mock.Of<IObjectManager>(), turnedOff, factory, new PracticeBattleRegistry(), health);

        Assert.Null(service.Start(initiator, responder));

        Assert.False(factory.WasAsked);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Start_WithoutABattle_ReturnsNothingAndDropsTheHealthRecords(bool throws)
    {
        factory.Creating = () =>
        {
            health.Remember(initiator);
            health.Remember(responder);
            if (throws) throw new InvalidOperationException("Stubbed failure");
        };
        var service = new PracticeBattleService(Mock.Of<IObjectManager>(), CreateRules(options), factory, new PracticeBattleRegistry(), health);

        Assert.Null(service.Start(initiator, responder));

        Assert.True(factory.WasAsked);
        Assert.False(health.HasRecord(initiator));
        Assert.False(health.HasRecord(responder));
    }

    private PracticeBattleRules CreateRules(ILiveModOptions modOptions) => new(modOptions, Mock.Of<IPlayerManager>(), hostility, factory,
        Mock.Of<IMapEventInitializationBarrier>(), new PracticeBattleRegistry());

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
    }

    /// <summary>Creates no battle, like the real factory for two parties that would get another kind.</summary>
    private sealed class StubBattleFactory : IFieldBattleFactory
    {
        public bool IsAvailable { get; set; } = true;
        public Action? Creating { get; set; }
        public bool WasAsked { get; private set; }

        public bool CanCreate(PartyBase attacker, PartyBase defender) => IsAvailable;

        public MapEvent Create(PartyBase attacker, PartyBase defender, Action<MapEvent> beforeInitialize)
        {
            WasAsked = true;
            Creating?.Invoke();
            return null!;
        }
    }
}
