using Coop.Api.Messaging;
using GameInterface.Services.Companions.Data;
using TaleWorlds.CampaignSystem;
using static TaleWorlds.CampaignSystem.CampaignBehaviors.CompanionGrievanceBehavior;

namespace GameInterface.Services.Companions.Messages;

public readonly struct GrievanceConsequence : IEvent
{
    public readonly Hero MainHero;
    public readonly GrievanceConsequenceType Type;

    public GrievanceConsequence(
        Hero mainHero,
        GrievanceConsequenceType type)
    {
        MainHero = mainHero;
        Type = type;
    }
}

public readonly struct OpenGrievanceConversation : IEvent
{
    public readonly Hero PlayerHero;
    public readonly Grievance Grievance;

    public OpenGrievanceConversation(
        Hero playerHero,
        Grievance grievance)
    {
        PlayerHero = playerHero;
        Grievance = grievance;
    }
}