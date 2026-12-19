using Coop.Api.Messaging;
using ProtoBuf;

namespace Missions.Messages;

/// <summary>A player asks the current battle host to move or release their own hero.</summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkArmyClaimRequest : ICommand
{
    [ProtoMember(1)] public readonly string InstanceId;
    [ProtoMember(2)] public readonly string LeaderId;
    [ProtoMember(3)] public readonly int HostEpoch;
    [ProtoMember(4)] public readonly ArmyClaim Claim;

    public NetworkArmyClaimRequest(string instanceId, string leaderId, int hostEpoch, ArmyClaim claim)
    {
        InstanceId = instanceId;
        LeaderId = leaderId;
        HostEpoch = hostEpoch;
        Claim = claim;
    }
}
