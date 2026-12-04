using Common.Messaging;
using GameInterface.Services.Companions.Data;
using TaleWorlds.CampaignSystem;
using static TaleWorlds.CampaignSystem.CampaignBehaviors.CompanionGrievanceBehavior;

namespace GameInterface.Services.Companions.Messages;

public readonly struct AcceptGrievanceConsequence : IEvent
{
    public readonly Hero MainHero;

    public AcceptGrievanceConsequence(Hero mainHero)
    {
        MainHero = mainHero;
    }
}

public readonly struct GrievanceConsequence : IEvent
{
    public readonly Hero MainHero;

    public GrievanceConsequence(Hero mainHero)
    {
        MainHero = mainHero;
    }
}

public readonly struct RejectGrievanceConsequence : IEvent
{
    public readonly Hero MainHero;

    public RejectGrievanceConsequence(Hero mainHero)
    {
        MainHero = mainHero;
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