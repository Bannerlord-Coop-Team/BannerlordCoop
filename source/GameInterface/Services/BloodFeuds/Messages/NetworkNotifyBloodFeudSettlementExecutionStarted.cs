using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.BloodFeuds.Messages;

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
