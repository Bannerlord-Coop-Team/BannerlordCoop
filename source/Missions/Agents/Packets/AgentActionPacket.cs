using Common.PacketHandlers;
using LiteNetLib;
using ProtoBuf;
using System;

namespace Missions.Agents.Packets
{
    /// <summary>
    /// A batch of DISCRETE action and guard-state changes for the agents the sender owns, sent ON CHANGE rather
    /// than polled. The receiver applies each action once and retains guard state for per-frame puppet input.
    /// These transitions must not be dropped or reordered, so this is <see cref="DeliveryMethod.ReliableOrdered"/>.
    /// </summary>
    [ProtoContract]
    public readonly struct AgentActionPacket : IPacket
    {
        internal const int ActionsField = 2;

        public DeliveryMethod DeliveryMethod => DeliveryMethod.ReliableOrdered;

        public PacketType PacketType => PacketType.AgentAction;

        [ProtoMember(1)]
        public Guid[] AgentIds { get; }
        [ProtoMember(ActionsField)]
        public AgentActionData[] Actions { get; }
        [ProtoMember(3)]
        public string ControllerId { get; }
        [ProtoMember(4, IsPacked = true)]
        public long[] Sequences { get; }
        [ProtoMember(5)]
        public int BattleHostEpoch { get; }

        public AgentActionPacket(
            string controllerId,
            Guid[] agentIds,
            AgentActionData[] actions,
            long[] sequences,
            int battleHostEpoch = 0)
        {
            ControllerId = controllerId;
            AgentIds = agentIds;
            Actions = actions;
            Sequences = sequences;
            BattleHostEpoch = battleHostEpoch;
        }
    }
}
