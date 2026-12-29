using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.BloodFeuds.Messages;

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
