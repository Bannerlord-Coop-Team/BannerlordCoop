using E2E.Tests.Services.Locations;
using E2E.Tests.Util;
using GameInterface.Services.Issues.Quests.FamilyFeud;
using HarmonyLib;
using Missions.Messages;
using SandBox.Missions.MissionLogics;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Library;
using Xunit.Abstractions;
using Quest = SandBox.Issues.FamilyFeudIssueBehavior.FamilyFeudIssueQuest;

namespace E2E.Tests.Services.Issues;

/// <summary>Run the quest's grant through both location controllers, stopping at native combat.</summary>
public class FamilyFeudFightTests : SettlementTestEnvironment
{
    public FamilyFeudFightTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EndingBeforeTheFirstHitReturnsTheNotableWithHisOriginalHealth(bool disconnect)
    {
        var (instance, _) = CreateSettlement("A", "B");
        var clients = Clients.ToArray();
        var host = EnterLocation(clients[0], instance);
        var starter = EnterLocation(clients[1], instance);
        var notable = SpawnNpc(host, CreateRegisteredObject<CharacterObject>(), new Vec3(2f, 0f, 0f), Vec2.Forward);
        var culprit = SpawnNpc(host, CreateRegisteredObject<CharacterObject>(), new Vec3(0f, 2f, 0f), Vec2.Forward);
        DrainNetwork();
        Tick(0f);

        var id = GetAgentInfo(host, notable).AgentId;
        var borrowed = GetAgentInfo(starter, id).Agent;
        var quest = (Quest)RuntimeHelpers.GetUninitializedObject(typeof(Quest));
        quest._culpritAgent = GetAgentInfo(starter, GetAgentInfo(host, culprit).AgentId).Agent;
        using var combat = new MethodCallRecorder(Priority.First,
            AccessTools.Method(typeof(MissionFightHandler), nameof(MissionFightHandler.StartCustomFight)));
        starter.Instance.Call(() =>
        {
            starter.Mission.Shell.MissionBehaviors.Add(new MissionFightHandler());
            borrowed.BaseHealthLimit = 100f;
            borrowed.HealthLimit = 110f;
            borrowed.Health = 71f;
            new FamilyFeudFight(quest, starter.Controller.Fight, starter.PlayerAgent, new() { borrowed }).Start(false);
            // The network flush on return delivers the grant.
            Assert.Equal(71f, borrowed.Health);
            Assert.Equal(110f, borrowed.HealthLimit);
        });

        Assert.Single(combat.CallsFor(starter.Instance));
        starter.Tick(0f);
        Assert.Equal(350f, GetAgentState(notable).Health);
        Assert.Equal(350f, notable.HealthLimit);
        if (disconnect) Disconnect(starter.Instance);
        else
        {
            starter.Instance.Call(() => FamilyFeudFight.Cancel(quest));
            Assert.Equal(71f, GetAgentState(borrowed).Health);
            Assert.Equal(110f, borrowed.HealthLimit);
            Assert.Equal(100f, borrowed.BaseHealthLimit);
            // The starter sends this before returning authority. Its own agent gets no echo.
            var cancel = Assert.Single(starter.Instance.NetworkSentMessages.GetMessages<NetworkLocationFight>(),
                message => message.State == LocationFightState.Cancelled);
            var returned = Assert.Single(cancel.Fighters, fighter => fighter.AgentId == id);
            Assert.Equal(71f, returned.Health);
            Assert.Equal(110f, returned.HealthLimit);
        }

        Assert.False(host.Controller.Fight.Busy);
        Assert.Equal("A", GetAgentInfo(host, id).CurrentAuthority);
        Assert.Equal(71f, GetAgentState(notable).Health);
        Assert.Equal(110f, notable.HealthLimit);
    }
}
