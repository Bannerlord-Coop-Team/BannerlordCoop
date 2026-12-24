using Coop.Api.Messaging;
using ProtoBuf;
using System;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace Missions.Agents.Messages;

/// <summary>
/// Replicates a player's battle-order gesture and exact vanilla recording to the other mission clients.
/// </summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkAgentVoicePlayed : IEvent
{
    [ProtoMember(1)]
    public Guid AgentId { get; }

    [ProtoMember(2)]
    public string VoiceTypeId { get; }

    [ProtoMember(3)]
    public string SampleName { get; }

    [ProtoMember(4)]
    public OrderGestureData? Gesture { get; }

    public NetworkAgentVoicePlayed(
        Guid agentId, string voiceTypeId, string sampleName, OrderGestureData? gesture = null)
    {
        AgentId = agentId;
        VoiceTypeId = voiceTypeId;
        SampleName = sampleName;
        Gesture = gesture;
    }
}

/// <summary>The order and presentation state that produced an issuer's command gesture.</summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct OrderGestureData
{
    [ProtoMember(1)]
    public OrderType Order { get; }

    [ProtoMember(2)]
    public WeaponClass WeaponClass { get; }

    [ProtoMember(3)]
    public bool IsMounted { get; }

    [ProtoMember(4)]
    public bool IsLeftStance { get; }

    public OrderGestureData(OrderType order, WeaponClass weaponClass, bool isMounted, bool isLeftStance)
    {
        Order = order;
        WeaponClass = weaponClass;
        IsMounted = isMounted;
        IsLeftStance = isLeftStance;
    }
}
