namespace GameInterface.Services.MapEvents.PlayerPartyInteractions;

public enum PlayerPartyInteractionPhase
{
    None,
    InitialOptions,
    OfferServices,
    WaitingForProposal,
    WaitingForResponse,
    ProposalPending,
    TradeActive,
    HostileDemandConfirm,
    HostileDemandPending,
    MercenaryConfirm,
    MarriageOptions,
    DivorceOptions
}

public enum PlayerPartyInteractionOption
{
    None,
    TradeProposal,
    OfferServices,
    JoinClan,
    Vassal,
    Mercenary,
    ConfirmMercenary,
    CancelMercenary,
    AcceptProposal,
    DeclineProposal,
    Leave,
    HostileDemand,
    ConfirmHostileDemand,
    CancelHostileDemand,
    RefuseHostileDemand,
    YieldHostileDemand,
    LeaveClan,
    RemoveFromClan,
    ProposeMarriage,
    PatrilinealMarriage,
    MatrilinealMarriage,
    CancelMarriage,
    RequestMapTracking,
    StopMapTracking,
    ProposeDivorce,
    DivorceStayInClan,
    DivorceLeaveClan,
    CancelDivorce,
    WithdrawProposal,
    PracticeBattle
}

public enum PlayerPartyInteractionVassalUnavailableReason
{
    None,
    TargetIsNotKingdomLeader,
    InitiatorHasNoClan,
    InitiatorIsInKingdom,
    InitiatorClanTierTooLow,
    KingdomFull
}

// Why the server refused a trade both players accepted.
public enum PlayerPartyTradeRefusedReason
{
    None,
    PartyMissing,
    LastShipAtSea,
    MarriageUnavailable,
    BloodFeudLeaderChanged,
    BloodFeudEnded,
    Error
}

public enum PlayerPartyInteractionMercenaryUnavailableReason
{
    None,
    InitiatorHasNoClan,
    InitiatorIsNotClanLeader,
    InitiatorClanTierTooLow,
    AlreadyMercenaryForThisKingdom,
    InitiatorClanHasSettlement,
    NotEnoughRelation,
    ClanIsInKingdom,
    TargetHasNoKingdom,
    IsAtWarWithTarget,
    IncompatibleWars,
    KingdomFull
}
public enum PlayerPartyInteractionProposal
{
    None,
    Trade,
    JoinClan,
    Vassal,
    Mercenary,
    HostileDemand,
    PatrilinealMarriage,
    MatrilinealMarriage,
    MapTracking,
    PracticeBattle
}

public enum PlayerPartyInteractionOutcomeType
{
    None,
    Left,
    TradeAccepted,
    TradeDeclined,
    ClanJoinAccepted,
    ClanJoinDeclined,
    VassalAccepted,
    VassalDeclined,
    MercenaryAccepted,
    MercenaryDeclined,
    Rejected,
    Disconnected,
    HostileDemandAccepted,
    HostileDemandYielded,
    ClanLeft,
    ClanMemberRemoved,
    MarriageAccepted,
    MarriageDeclined,
    MapTrackingAccepted,
    MapTrackingDeclined,
    MapTrackingStopped,
    Divorced,
    DivorcedAndLeftClan,
    ProposalWithdrawn,
    PracticeBattleAccepted,
    PracticeBattleDeclined,
    PracticeBattleUnavailable
}

public enum PlayerPartyInteractionDeniedReason
{
    None,
    Busy,
    Hostile
}
