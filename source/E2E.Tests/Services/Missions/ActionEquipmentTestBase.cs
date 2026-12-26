using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Common;
using Common.Util;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.Mock;
using E2E.Tests.Environment.MockEngine;
using Missions;
using Missions.Agents.Packets;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>Shares the three-client mission and packet setup across equipment scenarios.</summary>
public abstract class ActionEquipmentTestBase : MissionTestEnvironment
{
    protected ActionEquipmentTestBase(ITestOutputHelper output) : base(output, 3) { }

    protected static AgentActionPacket RevisionPacket(Agent owner, Guid id, long sequence,
        long revision, bool includeEquipment, string controller = "owner", int epoch = 0, long authorityRevision = 0)
    {
        var data = new AgentActionData(owner);
        return new AgentActionPacket(controller, new[] { id },
            new[] { data.WithEquipment(revision, includeEquipment ? data.Equipment : null, authorityRevision) },
            new[] { sequence }, epoch);
    }

    protected static MissionWeapon Weapon(string itemId, int usages = 1)
    {
        using var allowed = new AllowedThread();
        var item = new ItemObject { StringId = itemId };
        Assert.Equal(itemId, item.StringId);
        var weapon = new MissionWeapon(item, null, null);
        var weapons = new List<WeaponComponentData>();
        for (int i = 0; i < usages; i++)
            weapons.Add(new WeaponComponentData(null, WeaponClass.OneHandedSword, default));
        object boxed = weapon;
        typeof(MissionWeapon).GetField("_weapons", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .SetValue(boxed, weapons);
        return (MissionWeapon)boxed;
    }

    protected static AgentActionPacket Packet(Agent owner, Guid id, long sequence)
    {
        return new AgentActionPacket("owner", new[] { id },
            new[] { new AgentActionData(owner).WithEquipment(sequence, new AgentEquipmentData(owner)) }, new[] { sequence });
    }

    protected static void Drain() => GameThread.Run(() => { }, blocking: true);

    protected void RunScenario(Action<Context> scenario)
    {
        using var fixture = new MissionEngineFixture();
        EnvironmentInstance instance = Clients.First();
        SetControllerId(instance, "peer");
        instance.Call(() => scenario(new Context(fixture, instance)));
    }

    protected sealed class Context
    {
        public EnvironmentInstance Instance { get; }
        public MockMission Mission { get; }
        public ICoopMissionComponent Component { get; }
        public INetworkAgentRegistry Registry { get; }
        public MockBattleNetwork Network { get; }

        public Context(MissionEngineFixture fixture, EnvironmentInstance instance, ICoopMissionComponent component = null)
        {
            Instance = instance;
            Mission = fixture.CreateMission(instance);
            Component = component ?? instance.Resolve<ICoopMissionComponent>();
            Registry = Component.AgentRegistry;
            Network = instance.Resolve<MockBattleNetwork>();
        }

        public Agent Spawn(string owner, out MirrorAgent mirror, out Guid id)
        {
            Agent agent = Mission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop)
                .Controller(owner == "peer" ? AgentControllerType.AI : AgentControllerType.None));
            Assert.True(AgentMirror.TryGet(agent, out mirror));
            id = Guid.NewGuid();
            Assert.True(Registry.TryRegisterAgent(owner, id, agent));
            return agent;
        }

        public void Receive(AgentActionPacket packet)
        {
            Component.AgentActionHandler.HandlePacket(null, packet);
            Drain();
            Component.AgentActionHandler.ApplyRemoteGuardStates();
        }
    }
}
