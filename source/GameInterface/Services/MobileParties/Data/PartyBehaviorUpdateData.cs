using GameInterface.Services.MobileParties.Handlers;
using ProtoBuf;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MobileParties.Data;

/// <summary>
/// Contains the data used for <see cref="MobilePartyAi"/> behavior synchronisation.
/// </summary>
/// <seealso cref="MobilePartyBehaviorHandler"/>
[ProtoContract(SkipConstructor = true)]
public struct PartyBehaviorUpdateData
{
    [ProtoMember(1)]
    public readonly string MobilePartyId;

    [ProtoMember(2)]
    public readonly AiBehavior NewAiBehavior;

    [ProtoMember(3)]
    public readonly string InteractablePointId;

    [ProtoMember(4)]
    public readonly CampaignVec2 BestTargetPoint;

    [ProtoMember(5)]
    public CampaignVec2 PartyPosition { get; set; }

    [ProtoMember(6)]
    public readonly AiBehavior DefaultBehavior;

    [ProtoMember(7)]
    public readonly CampaignVec2 TargetPosition;

    [ProtoMember(8)]
    public readonly MobileParty.NavigationType DesiredAiNavigationType;

    // Server-authored updates leave the origin null.
    [ProtoMember(9)]
    public string OriginControllerId { get; set; }

    [ProtoMember(10)]
    public bool ForcePosition { get; set; }

    [ProtoMember(11)]
    public string TargetPartyId { get; set; }

    [ProtoMember(12)]
    public string TargetSettlementId { get; set; }

    [ProtoMember(13)]
    public CampaignVec2 MoveTargetPoint { get; set; }

    [ProtoMember(14)]
    public bool IsTargetingPort { get; set; }

    [ProtoMember(15)]
    public MoveModeType PartyMoveMode { get; set; }

    [ProtoMember(16)]
    public string MoveTargetPartyId { get; set; }

    [ProtoMember(17)]
    public bool IsInteractableAnchor { get; set; }

    [ProtoMember(18)]
    public bool IsCurrentlyAtSea { get; set; }

    [ProtoMember(19)]
    public bool ResetMovementToHold { get; set; }

    [ProtoMember(20)]
    public bool IsInteractableWreckage { get; set; }

    public PartyBehaviorUpdateData(
        string mobilePartyId,
        AiBehavior newAiBehavior,
        string interactablePointId,
        CampaignVec2 bestTargetPoint,
        CampaignVec2 partyPosition,
        AiBehavior defaultBehavior,
        CampaignVec2 targetPosition,
        MobileParty.NavigationType desiredAiNavigationType)
    {
        MobilePartyId = mobilePartyId;
        NewAiBehavior = newAiBehavior;
        InteractablePointId = interactablePointId;
        BestTargetPoint = bestTargetPoint;
        PartyPosition = partyPosition;
        DefaultBehavior = defaultBehavior;
        TargetPosition = targetPosition;
        DesiredAiNavigationType = desiredAiNavigationType;
        OriginControllerId = null;
        ForcePosition = false;
        TargetPartyId = null;
        TargetSettlementId = null;
        MoveTargetPoint = targetPosition;
        IsTargetingPort = false;
        PartyMoveMode = MoveModeType.Hold;
        MoveTargetPartyId = null;
        IsInteractableAnchor = false;
        IsCurrentlyAtSea = false;
        ResetMovementToHold = false;
        IsInteractableWreckage = false;
    }
}

[ProtoContract(SkipConstructor = true)]
public struct NetworkPartyBehaviorUpdateData : IEquatable<NetworkPartyBehaviorUpdateData>
{
    private CampaignVec2? targetPosition;
    private CampaignVec2? moveTargetPoint;

    [ProtoMember(1)] public uint MobilePartyId { get; set; }
    [ProtoMember(2)] public AiBehavior NewAiBehavior { get; set; }
    [ProtoMember(3)] public uint InteractablePointId { get; set; }
    [ProtoMember(4)] public CampaignVec2 BestTargetPoint { get; set; }
    [ProtoMember(5)] public CampaignVec2 PartyPosition { get; set; }
    [ProtoMember(6)] public AiBehavior DefaultBehavior { get; set; }
    // TargetPosition and MoveTargetPoint are left off the wire when equal to BestTargetPoint, and read back as it.
    public CampaignVec2 TargetPosition { get => targetPosition ?? BestTargetPoint; set => targetPosition = value; }
    [ProtoMember(7)] private CampaignVec2? SentTargetPosition { get => OmitIfBestTarget(TargetPosition); set => targetPosition = value; }
    [ProtoMember(8)] public MobileParty.NavigationType DesiredAiNavigationType { get; set; }
    [ProtoMember(9)] public string OriginControllerId { get; set; }
    [ProtoMember(10)] public bool ForcePosition { get; set; }
    [ProtoMember(11)] public uint TargetPartyId { get; set; }
    [ProtoMember(12)] public uint TargetSettlementId { get; set; }
    public CampaignVec2 MoveTargetPoint { get => moveTargetPoint ?? BestTargetPoint; set => moveTargetPoint = value; }
    [ProtoMember(13)] private CampaignVec2? SentMoveTargetPoint { get => OmitIfBestTarget(MoveTargetPoint); set => moveTargetPoint = value; }
    [ProtoMember(14)] public bool IsTargetingPort { get; set; }
    [ProtoMember(15)] public MoveModeType PartyMoveMode { get; set; }
    [ProtoMember(16)] public uint MoveTargetPartyId { get; set; }
    [ProtoMember(17)] public bool IsInteractableAnchor { get; set; }
    [ProtoMember(18)] public bool IsCurrentlyAtSea { get; set; }
    [ProtoMember(19)] public bool ResetMovementToHold { get; set; }
    [ProtoMember(20)] public bool IsInteractableWreckage { get; set; }

    private CampaignVec2? OmitIfBestTarget(CampaignVec2 point) => point == BestTargetPoint ? (CampaignVec2?)null : point;

    public bool Equals(NetworkPartyBehaviorUpdateData other) =>
        MobilePartyId == other.MobilePartyId &&
        NewAiBehavior == other.NewAiBehavior &&
        InteractablePointId == other.InteractablePointId &&
        BestTargetPoint == other.BestTargetPoint &&
        PartyPosition == other.PartyPosition &&
        DefaultBehavior == other.DefaultBehavior &&
        TargetPosition == other.TargetPosition &&
        DesiredAiNavigationType == other.DesiredAiNavigationType &&
        OriginControllerId == other.OriginControllerId &&
        ForcePosition == other.ForcePosition &&
        TargetPartyId == other.TargetPartyId &&
        TargetSettlementId == other.TargetSettlementId &&
        MoveTargetPoint == other.MoveTargetPoint &&
        IsTargetingPort == other.IsTargetingPort &&
        PartyMoveMode == other.PartyMoveMode &&
        MoveTargetPartyId == other.MoveTargetPartyId &&
        IsInteractableAnchor == other.IsInteractableAnchor &&
        IsCurrentlyAtSea == other.IsCurrentlyAtSea &&
        ResetMovementToHold == other.ResetMovementToHold &&
        IsInteractableWreckage == other.IsInteractableWreckage;

    public override bool Equals(object obj) =>
        obj is NetworkPartyBehaviorUpdateData data && Equals(data);

    public override int GetHashCode() => MobilePartyId.GetHashCode();
}
