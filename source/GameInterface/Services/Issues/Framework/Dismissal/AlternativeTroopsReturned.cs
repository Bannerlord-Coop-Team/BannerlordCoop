using Coop.Api.Messaging;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Dismissal;

/// <summary>Published on the server once an issue's sent troops returned, by vanilla or by their quest.</summary>
public readonly struct AlternativeTroopsReturned : IEvent
{
    public readonly IssueBase Issue;
    public readonly Hero[] Companions;

    public AlternativeTroopsReturned(IssueBase issue, Hero[] companions)
    {
        Issue = issue;
        Companions = companions;
    }
}
