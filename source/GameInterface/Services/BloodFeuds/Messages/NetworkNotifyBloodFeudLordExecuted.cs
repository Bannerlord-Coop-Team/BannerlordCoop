using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.BloodFeuds.Messages;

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
