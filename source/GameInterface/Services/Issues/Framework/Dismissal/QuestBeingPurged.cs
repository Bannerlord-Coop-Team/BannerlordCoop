using Coop.Api.Messaging;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.Issues.Framework.Dismissal;

/// <summary>Lets a disabled quest close a staged encounter before dismissal clears its references.</summary>
public readonly struct QuestBeingPurged : IEvent
{
    public readonly QuestBase Quest;

    public QuestBeingPurged(QuestBase quest) => Quest = quest;
}
