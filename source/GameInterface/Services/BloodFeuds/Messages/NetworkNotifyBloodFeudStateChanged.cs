using Coop.Api.Messaging;
using GameInterface.Services.BloodFeuds.Data;
using ProtoBuf;

namespace GameInterface.Services.BloodFeuds.Messages;

[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkNotifyBloodFeudStateChanged : ICommand
{
    [ProtoMember(1)]
    public readonly string ClanId;

    [ProtoMember(2)]
    public readonly BloodFeudChangeDetail Detail;

    [ProtoMember(3)]
    public readonly int PenalizedClanCount;

    public NetworkNotifyBloodFeudStateChanged(string clanId, BloodFeudChangeDetail detail, int penalizedClanCount)
    {
        ClanId = clanId;
        Detail = detail;
        PenalizedClanCount = penalizedClanCount;
    }
}
