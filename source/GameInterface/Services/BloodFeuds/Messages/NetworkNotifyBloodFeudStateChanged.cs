using Common.Messaging;
using GameInterface.Services.BloodFeuds.Data;
using ProtoBuf;

namespace GameInterface.Services.BloodFeuds.Messages;

[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkNotifyBloodFeudStateChanged : ICommand
{
    [ProtoMember(1)]
    public readonly string ClanId;

    [ProtoMember(2)]
    public readonly bool HasBloodFeud;

    [ProtoMember(3)]
    public readonly BloodFeudChangeDetail Detail;

    [ProtoMember(4)]
    public readonly int PenalizedClanCount;

    public NetworkNotifyBloodFeudStateChanged(string clanId, bool hasBloodFeud, BloodFeudChangeDetail detail, int penalizedClanCount)
    {
        ClanId = clanId;
        HasBloodFeud = hasBloodFeud;
        Detail = detail;
        PenalizedClanCount = penalizedClanCount;
    }
}
