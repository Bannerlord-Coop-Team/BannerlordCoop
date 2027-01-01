using Coop.Api.Messaging;
using ProtoBuf;
using TaleWorlds.Localization;

namespace GameInterface.Services.Issues.Quests.LordsNeedsTutor;

[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkTutorReward : ICommand
{
    [ProtoMember(1)] public readonly TextObject Message;

    public NetworkTutorReward(TextObject message) => Message = message;
}
