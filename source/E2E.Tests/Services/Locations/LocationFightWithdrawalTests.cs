using Coop.Api.Messaging;
using GameInterface.Services.Locations;
using Missions.Messages;
using SandBox.Missions.MissionLogics;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Library;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Locations;

/// <summary>Exercises the location controllers on both sides of a fight grant.</summary>
public class LocationFightWithdrawalTests : SettlementTestEnvironment
{
    public LocationFightWithdrawalTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void GrantedFight_ReturnsSurvivingNpcToHost(bool disconnect, bool cancel)
    {
        var (instance, _) = CreateSettlement("A", "B");
        var clients = Clients.ToArray();
        var host = EnterLocation(clients[0], instance);
        var starter = EnterLocation(clients[1], instance);
        var npc = SpawnNpc(host, CreateRegisteredObject<CharacterObject>(), new Vec3(2f, 0f, 0f), Vec2.Forward);
        DrainNetwork();
        Tick(0f);

        var id = GetAgentInfo(host, npc).AgentId;
        var borrowed = GetAgentInfo(starter, id).Agent;
        var originalTeam = GetAgentState(npc).Team;
        var results = new List<bool>();
        MissionFightHandler.OnFightEndDelegate complete = null;
        starter.Instance.Call(() =>
        {
            starter.Mission.Shell.MissionBehaviors.Add(new MissionFightHandler());
            starter.Controller.Fight.Request(new() { starter.PlayerAgent }, new() { borrowed },
                callback => complete = callback, results.Add);
        });

        Assert.Same(host.Controller.Fight, host.Instance.Resolve<ILocationFightRegistry>().Current);
        Assert.Same(starter.Controller.Fight, starter.Instance.Resolve<ILocationFightRegistry>().Current);
        Assert.NotNull(complete);
        Assert.True(host.Controller.Fight.Busy);
        Assert.True(starter.Controller.Fight.Busy);
        Assert.Equal("B", GetAgentInfo(host, id).CurrentAuthority);
        Assert.Equal("B", GetAgentInfo(starter, id).CurrentAuthority);
        starter.Instance.Call(() => borrowed.Health = 37f);
        starter.Tick(0f);
        Assert.Equal(37f, GetAgentState(borrowed).Health);
        Assert.Equal(37f, GetAgentState(npc).Health);

        if (disconnect)
        {
            Disconnect(starter.Instance);
            Assert.Null(starter.Instance.Resolve<ILocationFightRegistry>().Current);
            Assert.Empty(results);
        }
        else
        {
            starter.Instance.Call(() =>
            {
                if (cancel) starter.Controller.Fight.Cancel(results.Add);
                // A late native finish must not turn an explicit cancellation into a win.
                complete(true);
            });
            if (cancel) Assert.Empty(results);
            else Assert.True(Assert.Single(results));
            Assert.Equal("A", GetAgentInfo(starter, id).CurrentAuthority);
        }

        Assert.False(starter.Controller.Fight.Busy);
        Assert.False(host.Controller.Fight.Busy);
        Assert.Equal("A", GetAgentInfo(host, id).CurrentAuthority);
        Assert.Same(originalTeam, GetAgentState(npc).Team);
        Assert.Equal(37f, GetAgentState(npc).Health);
    }

    [Fact]
    public void WithdrawBeforeGrant_CancelsForSpectatorWithoutStartingOrCallingBack()
    {
        var (instance, _) = CreateSettlement("A", "B");
        var clients = Clients.ToArray();
        var owner = EnterLocation(clients[0], instance);
        var enemy = SpawnNpc(owner, CreateRegisteredObject<CharacterObject>(), new Vec3(2f, 0f, 0f), new Vec2(0f, 1f));
        var spectator = clients[1];
        var received = new List<NetworkLocationFight>();
        ConnectRegisteredPlayer(spectator, "B");
        spectator.Call(() => spectator.Resolve<IMessageBroker>().Subscribe<NetworkLocationFight>(p => received.Add(p.What)));
        MakeLocationMissionReady(spectator, instance);

        var fight = owner.Controller.Fight;
        int calls = 0;
        void Finished(bool won) => calls++;
        owner.Instance.Call(() =>
        {
            owner.Mission.Shell.MissionBehaviors.Add(new MissionFightHandler());
            fight.StartRefused += _ => calls++;
            fight.Request(new() { owner.PlayerAgent }, new() { enemy }, _ => calls++, Finished);
            fight.WithdrawPending(_ => calls++);
            Assert.True(fight.Busy);
            // The network flush on return delivers the grant after the caller has finished.
            fight.WithdrawPending(Finished);
            Assert.False(fight.Busy);
            Assert.Empty(received);
        });

        Assert.Collection(received,
            grant => Assert.Equal(LocationFightState.Start, grant.State),
            cancel => Assert.Equal(LocationFightState.Cancelled, cancel.State));
        Assert.Equal(received[0].FightId, received[1].FightId);
        Assert.False(fight.Busy);
        Assert.Equal(0, calls);
    }
}
