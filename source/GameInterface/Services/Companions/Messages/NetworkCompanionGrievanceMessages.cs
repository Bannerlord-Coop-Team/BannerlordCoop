using Common.Messaging;
using GameInterface.Services.Companions.Data;
using ProtoBuf;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.Companions.Messages;

[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkAcceptGrievanceConsequence : ICommand
{
    [ProtoMember(1)]
    public readonly string MainHeroId;

    public NetworkAcceptGrievanceConsequence(string mainHeroId)
    {
        MainHeroId = mainHeroId;
    }
}

[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkGrievanceConsequence : ICommand
{
    [ProtoMember(1)]
    public readonly string MainHeroId;

    public NetworkGrievanceConsequence(string mainHeroId)
    {
        MainHeroId = mainHeroId;
    }
}

[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkRejectGrievanceConsequence : ICommand
{
    [ProtoMember(1)]
    public readonly string MainHeroId;

    public NetworkRejectGrievanceConsequence(string mainHeroId)
    {
        MainHeroId = mainHeroId;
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