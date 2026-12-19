using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.BloodFeuds.Messages;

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
