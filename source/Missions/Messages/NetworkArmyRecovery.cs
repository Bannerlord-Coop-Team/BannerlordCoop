using Common.Messaging;
using GameInterface.Services.MapEvents.TroopSupply;
using ProtoBuf;

namespace Missions.Messages;

/// <summary>A newly elected host asks each surviving member for its last decision.</summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkRequestArmyPlan : ICommand
{
    [ProtoMember(1)] public readonly string InstanceId;
    [ProtoMember(2)] public readonly string HostId;
    [ProtoMember(3)] public readonly int HostEpoch;

    public NetworkRequestArmyPlan(string instanceId, string hostId, int hostEpoch)
    {
        InstanceId = instanceId;
        HostId = hostId;
        HostEpoch = hostEpoch;
    }
}

/// <summary>Election reply. A null plan means this member received no decision.</summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkArmyPlanSnapshot : IEvent
{
    [ProtoMember(1)] public readonly string InstanceId;
    [ProtoMember(2)] public readonly string ControllerId;
    [ProtoMember(3)] public readonly int HostEpoch;
    [ProtoMember(4)] public readonly NetworkArmyPlan LastPlan;

    public NetworkArmyPlanSnapshot(string instanceId, string controllerId, int hostEpoch, NetworkArmyPlan lastPlan)
    {
        InstanceId = instanceId;
        ControllerId = controllerId;
        HostEpoch = hostEpoch;
        LastPlan = lastPlan;
    }
}

/// <summary>The host supplies its regranted parties to one surviving layout provider.</summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkRequestInitialArmyLayout : ICommand
{
    [ProtoMember(1)] public readonly string InstanceId;
    [ProtoMember(2)] public readonly string HostId;
    [ProtoMember(3)] public readonly int HostEpoch;
    [ProtoMember(4)] public readonly PartyReserve[] HostGrants;

    public NetworkRequestInitialArmyLayout(string instanceId, string hostId, int hostEpoch, PartyReserve[] hostGrants)
    {
        InstanceId = instanceId;
        HostId = hostId;
        HostEpoch = hostEpoch;
        HostGrants = hostGrants;
    }
}

/// <summary>The selected survivor returns its verified, untouched split to the host.</summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkInitialArmyLayout : IEvent
{
    [ProtoMember(1)] public readonly string InstanceId;
    [ProtoMember(2)] public readonly string ControllerId;
    [ProtoMember(3)] public readonly int HostEpoch;
    [ProtoMember(4)] public readonly NetworkArmyDeployment InitialLayout;

    public NetworkInitialArmyLayout(string instanceId, string controllerId, int hostEpoch, NetworkArmyDeployment initialLayout)
    {
        InstanceId = instanceId;
        ControllerId = controllerId;
        HostEpoch = hostEpoch;
        InitialLayout = initialLayout;
    }
}

/// <summary>The first returning supplier can field parties whose private copies disappeared.</summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkRestoreArmySupply : ICommand
{
    [ProtoMember(1)] public readonly string InstanceId;
    [ProtoMember(2)] public readonly int HostEpoch;
    [ProtoMember(3)] public readonly PartyReserve[] HostGrants;
    [ProtoMember(4)] public readonly string[] LostPreviews;

    public NetworkRestoreArmySupply(string instanceId, int hostEpoch, PartyReserve[] hostGrants, string[] lostPreviews)
    {
        InstanceId = instanceId;
        HostEpoch = hostEpoch;
        HostGrants = hostGrants;
        LostPreviews = lostPreviews;
    }
}
