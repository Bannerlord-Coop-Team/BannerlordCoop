using Coop.Api.Messaging;
using GameInterface.Services.MapEventParties;
using GameInterface.Services.Party.Data;
using GameInterface.Services.TroopRosters.Data;
using Helpers;
using ProtoBuf;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;

namespace GameInterface.Services.Party.Messages;

[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkCompleteDoneLogic : ICommand
{
    [ProtoMember(1)]
    public readonly string MainHeroId;

    [ProtoMember(2)]
    public readonly FlattenedTroop[] ReleasedPrisonersRoster;

    [ProtoMember(3)]
    public readonly FlattenedTroop[] TakenPrisonersRoster;

    [ProtoMember(4)]
    public readonly FlattenedTroop[] RecruitedPrisonersRoster;

    [ProtoMember(5)]
    public readonly TroopRosterData LeftMemberRosterData;

    [ProtoMember(6)]
    public readonly TroopRosterData LeftPrisonerRosterData;

    [ProtoMember(7)]
    public readonly TroopRosterData RightMemberRosterData;

    [ProtoMember(8)]
    public readonly TroopRosterData RightPrisonerRosterData;

    [ProtoMember(9)]
    public readonly ItemRosterElement[] RightOwnerPartyItemRosterData;

    [ProtoMember(10)]
    public readonly UpgradedTroopHistoryData UpgradedTroopHistoryIds;

    [ProtoMember(11)]
    public readonly string LeftPartyId;

    [ProtoMember(12)]
    public readonly string LeftPrisonerRosterId;

    [ProtoMember(13)]
    public readonly int PartyGoldChangeAmount;

    [ProtoMember(14)]
    public readonly int PartyInfluenceChangeAmount;

    [ProtoMember(15)]
    public readonly float PartyMoraleChangeAmount;

    [ProtoMember(16)]
    public readonly bool DoNotApplyGoldTransactions;

    [ProtoMember(17)]
    public readonly CampaignVec2 ReleaserPartyPosition;

    [ProtoMember(18)]
    public readonly PartyScreenHelper.PartyScreenMode PartyScreenMode;

    [ProtoMember(19)]
    public readonly TroopRosterOrderData RightMemberOrderData;

    [ProtoMember(20)]
    public readonly bool ApplyReleasedAndTakenPrisonerActions;

    [ProtoMember(21)]
    public readonly string DonationSettlementId;

    [ProtoMember(22)]
    public readonly FlattenedTroop[] DonatedPrisonersRoster;

    [ProtoMember(23)]
    public readonly string ForceTransferId;
    // Filled by IAlternativeSolutionPicker when the commit sends troops for an issue
    [ProtoMember(24)] public readonly string IssueOwnerId;
    [ProtoMember(25)] public readonly string IssueId;
    // Filled by IPartyCommitHandIn when the commit hands troops in for a quest
    [ProtoMember(26)] public readonly string HandInIssueOwnerId;
    [ProtoMember(27)] public readonly string HandInIssueId;

    public NetworkCompleteDoneLogic(
        string mainHeroId,
        FlattenedTroop[] releasedPrisonersRoster,
        FlattenedTroop[] takenPrisonersRoster,
        FlattenedTroop[] recruitedPrisonersRoster,
        TroopRosterData leftMemberRosterData,
        TroopRosterData leftPrisonerRosterData,
        TroopRosterData rightMemberRosterData,
        TroopRosterData rightPrisonerRosterData,
        ItemRosterElement[] rightOwnerPartyItemRosterData,
        UpgradedTroopHistoryData upgradedTroopHistoryIds,
        string leftPartyId,
        string leftPrisonerRosterId,
        int partyGoldChangeAmount,
        int partyInfluenceChangeAmount,
        float partyMoraleChangeAmount,
        bool doNotApplyGoldTransactions,
        CampaignVec2 releaserPartyPosition,
        PartyScreenHelper.PartyScreenMode partyScreenMode,
        TroopRosterOrderData rightMemberOrderData,
        bool applyReleasedAndTakenPrisonerActions = false,
        string donationSettlementId = null,
        FlattenedTroop[] donatedPrisonersRoster = null,
        string forceTransferId = null, string issueOwnerId = null, string issueId = null,
        string handInIssueOwnerId = null, string handInIssueId = null)
    {
        MainHeroId = mainHeroId;
        ReleasedPrisonersRoster = releasedPrisonersRoster;
        TakenPrisonersRoster = takenPrisonersRoster;
        RecruitedPrisonersRoster = recruitedPrisonersRoster;
        LeftMemberRosterData = leftMemberRosterData;
        LeftPrisonerRosterData = leftPrisonerRosterData;
        RightMemberRosterData = rightMemberRosterData;
        RightPrisonerRosterData = rightPrisonerRosterData;
        RightOwnerPartyItemRosterData = rightOwnerPartyItemRosterData;
        UpgradedTroopHistoryIds = upgradedTroopHistoryIds;
        LeftPartyId = leftPartyId;
        LeftPrisonerRosterId = leftPrisonerRosterId;
        PartyGoldChangeAmount = partyGoldChangeAmount;
        PartyInfluenceChangeAmount = partyInfluenceChangeAmount;
        PartyMoraleChangeAmount = partyMoraleChangeAmount;
        DoNotApplyGoldTransactions = doNotApplyGoldTransactions;
        ReleaserPartyPosition = releaserPartyPosition;
        PartyScreenMode = partyScreenMode;
        RightMemberOrderData = rightMemberOrderData;
        ApplyReleasedAndTakenPrisonerActions = applyReleasedAndTakenPrisonerActions;
        DonationSettlementId = donationSettlementId;
        DonatedPrisonersRoster = donatedPrisonersRoster;
        ForceTransferId = forceTransferId;
        IssueOwnerId = issueOwnerId;
        IssueId = issueId;
        HandInIssueOwnerId = handInIssueOwnerId;
        HandInIssueId = handInIssueId;
    }
}
