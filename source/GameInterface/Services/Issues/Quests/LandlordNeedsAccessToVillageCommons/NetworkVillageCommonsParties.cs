using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Issues.Quests.LandlordNeedsAccessToVillageCommons;

/// <summary>Identifies the escort and, once spawned, its pursuers for the owner's map and dialogue.</summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkVillageCommonsParties : ICommand
{
    [ProtoMember(1)] public readonly string IssueOwnerId;
    [ProtoMember(2)] public readonly string IssueId;
    [ProtoMember(3)] public readonly string HerdersId;
    [ProtoMember(4)] public readonly string RivalId;

    public NetworkVillageCommonsParties(string issueOwnerId, string issueId, string herdersId, string rivalId)
    {
        IssueOwnerId = issueOwnerId;
        IssueId = issueId;
        HerdersId = herdersId;
        RivalId = rivalId;
    }
}
