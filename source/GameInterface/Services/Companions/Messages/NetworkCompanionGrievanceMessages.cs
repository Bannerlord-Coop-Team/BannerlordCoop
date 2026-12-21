using Coop.Api.Messaging;
using GameInterface.Services.Companions.Data;
using ProtoBuf;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.Companions.Messages;

[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkGrievanceConsequence : ICommand
{
    [ProtoMember(1)]
    public readonly string MainHeroId;

    [ProtoMember(2)]
    public readonly GrievanceConsequenceType Type;

    public NetworkGrievanceConsequence(
        string mainHeroId,
        GrievanceConsequenceType type)
    {
        MainHeroId = mainHeroId;
        Type = type;
    }
}

[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkClearCurrentGrievance : ICommand { }

[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkOpenGrievanceConversation : ICommand
{
    [ProtoMember(1)]
    public readonly string PlayerHeroId;

    [ProtoMember(2)]
    public readonly GrievanceData GrievanceData;

    public NetworkOpenGrievanceConversation(
        string playerHeroId,
        GrievanceData grievanceData)
    {
        PlayerHeroId = playerHeroId;
        GrievanceData = grievanceData;
    }
}

[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkConversationOpenedSuccessfully : ICommand
{
    [ProtoMember(1)]
    public readonly string PlayerHeroId;

    public NetworkConversationOpenedSuccessfully(string playerHeroId)
    {
        PlayerHeroId = playerHeroId;
    }
}