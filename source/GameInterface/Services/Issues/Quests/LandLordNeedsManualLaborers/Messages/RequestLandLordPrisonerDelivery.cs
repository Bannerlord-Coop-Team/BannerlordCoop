using Common.Messaging;
using GameInterface.Services.TroopRosters.Data;
using ProtoBuf;

namespace GameInterface.Services.Issues.Quests.LandLordNeedsManualLaborers.Messages;

/// <summary>
/// Sent by the owner right before the prisoner screen's commit, with the prisoners it hands to the landowner.
/// </summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct RequestLandLordPrisonerDelivery : ICommand
{
    [ProtoMember(1)] public readonly string IssueOwnerId;
    [ProtoMember(2)] public readonly string IssueId;
    [ProtoMember(3)] public readonly TroopRosterData Prisoners;

    public RequestLandLordPrisonerDelivery(string issueOwnerId, string issueId, TroopRosterData prisoners)
    {
        IssueOwnerId = issueOwnerId;
        IssueId = issueId;
        Prisoners = prisoners;
    }
}
