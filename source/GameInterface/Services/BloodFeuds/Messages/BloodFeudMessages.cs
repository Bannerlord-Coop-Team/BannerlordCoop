using Common.Messaging;
using GameInterface.Services.BloodFeuds.Data;
using ProtoBuf;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem.Actions;

namespace GameInterface.Services.BloodFeuds.Messages;

public readonly struct InitializeClientBloodFeudData : IEvent
{
    public readonly BloodFeudPlayerData BloodFeudPlayerData;

    public InitializeClientBloodFeudData(BloodFeudPlayerData bloodFeudPlayerData)
    {
        BloodFeudPlayerData = bloodFeudPlayerData;
    }
}

/// <summary>
/// Every blood feud of the receiving client's player, keyed by clan id
/// </summary>
[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkUpdateBloodFeuds : ICommand
{
    [ProtoMember(1)]
    public readonly Dictionary<string, BloodFeudData> Feuds;
    // Only sent when the player enters a clan, so a count change doesn't show the notices again
    [ProtoMember(2)]
    public readonly Dictionary<string, PendingSettlementExecution> PendingExecutions;

    public NetworkUpdateBloodFeuds(Dictionary<string, BloodFeudData> feuds, Dictionary<string, PendingSettlementExecution> pendingExecutions = null)
    {
        Feuds = feuds;
        PendingExecutions = pendingExecutions;
    }
}

[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkNotifyBloodFeudStateChanged : ICommand
{
    [ProtoMember(1)]
    public readonly string ClanId;
    [ProtoMember(2)]
    public readonly bool HasBloodFeud;
    [ProtoMember(3)]
    public readonly ChangeBloodFeudStateAction.ChangeBloodFeudActionDetail Detail;
    [ProtoMember(4)]
    public readonly int PenalizedClanCount;
    // Player clans settle a feud with each other in a trade, which vanilla's details have no text for
    [ProtoMember(5)]
    public readonly bool SettledByAgreement;

    public NetworkNotifyBloodFeudStateChanged(string clanId, bool hasBloodFeud, ChangeBloodFeudStateAction.ChangeBloodFeudActionDetail detail, int penalizedClanCount, bool settledByAgreement)
    {
        ClanId = clanId;
        HasBloodFeud = hasBloodFeud;
        Detail = detail;
        PenalizedClanCount = penalizedClanCount;
        SettledByAgreement = settledByAgreement;
    }
}

[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkNotifyBloodFeudClanMemberExecuted : ICommand
{
    [ProtoMember(1)]
    public readonly string ExecutedHeroId;
    [ProtoMember(2)]
    public readonly string ExecutorHeroId;

    public NetworkNotifyBloodFeudClanMemberExecuted(string executedHeroId, string executorHeroId)
    {
        ExecutedHeroId = executedHeroId;
        ExecutorHeroId = executorHeroId;
    }
}

[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkNotifyBloodFeudLordExecuted : ICommand
{
    [ProtoMember(1)]
    public readonly string ExecutedHeroId;
    [ProtoMember(2)]
    public readonly string ClanMemberId;

    public NetworkNotifyBloodFeudLordExecuted(string executedHeroId, string clanMemberId)
    {
        ExecutedHeroId = executedHeroId;
        ClanMemberId = clanMemberId;
    }
}

[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkNotifyBloodFeudClanMemberCaptured : ICommand
{
    [ProtoMember(1)]
    public readonly string ClanMemberId;
    [ProtoMember(2)]
    public readonly string FeudedClanId;

    public NetworkNotifyBloodFeudClanMemberCaptured(string clanMemberId, string feudedClanId)
    {
        ClanMemberId = clanMemberId;
        FeudedClanId = feudedClanId;
    }
}

[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkNotifyBloodFeudSettlementExecutionStarted : ICommand
{
    [ProtoMember(1)]
    public readonly string ClanMemberId;
    [ProtoMember(2)]
    public readonly string FeudedClanId;
    [ProtoMember(3)]
    public readonly string SettlementId;
    [ProtoMember(4)]
    public readonly long ExecutionDateTicks;

    public NetworkNotifyBloodFeudSettlementExecutionStarted(string clanMemberId, string feudedClanId, string settlementId, long executionDateTicks)
    {
        ClanMemberId = clanMemberId;
        FeudedClanId = feudedClanId;
        SettlementId = settlementId;
        ExecutionDateTicks = executionDateTicks;
    }
}

[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkNotifyBloodFeudSettlementExecutionCancelled : ICommand
{
    [ProtoMember(1)]
    public readonly string ClanMemberId;
    [ProtoMember(2)]
    public readonly string FeudedClanId;

    public NetworkNotifyBloodFeudSettlementExecutionCancelled(string clanMemberId, string feudedClanId)
    {
        ClanMemberId = clanMemberId;
        FeudedClanId = feudedClanId;
    }
}

[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkSettleBloodFeudByRansomPayment : ICommand
{
    [ProtoMember(1)]
    public readonly string ClanId;
    // The price the player agreed to, which the server's counts can have moved past
    [ProtoMember(2)]
    public readonly int BloodMoney;

    public NetworkSettleBloodFeudByRansomPayment(string clanId, int bloodMoney)
    {
        ClanId = clanId;
        BloodMoney = bloodMoney;
    }
}
