using GameInterface.Services.Clans.Extensions;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using SandBox.Issues;
using System.IO;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Settlements;
using Issue = SandBox.Issues.TheSpyPartyIssueQuestBehavior.TheSpyPartyIssue;

namespace GameInterface.Services.Issues.Quests.TheSpyParty;

/// <summary>Uses the town selected by the server when the lord offered the issue.</summary>
internal sealed class TheSpyPartyCreationCaptureStrategy : ICreationCaptureStrategy
{
    private readonly IObjectManager objects;

    public TheSpyPartyCreationCaptureStrategy(IObjectManager objects) => this.objects = objects;

    public byte[] Capture(IssueBase issue)
    {
        if (!objects.TryGetIdWithLogging(((Issue)issue)._selectedSettlement, out var id))
            throw new InvalidDataException("The spy's town has no network id.");
        return Encoding.UTF8.GetBytes(id);
    }

    public IssueBase CreateIssue(Hero issueOwner, byte[] captured)
    {
        if (!objects.TryGetObjectWithLogging<Settlement>(Encoding.UTF8.GetString(captured), out var town))
            throw new InvalidDataException("The spy's town is missing.");
        return new Issue(issueOwner, town);
    }

    public void ApplyAfterCreation(IssueBase issue, byte[] captured) { }

    public bool TryBuildDebugCapture(Hero issueOwner, out byte[] captured)
    {
        captured = null;
        var behavior = Campaign.Current.GetCampaignBehavior<TheSpyPartyIssueQuestBehavior>();
        if (behavior == null || !issueOwner.IsAlive || issueOwner.Clan == null || issueOwner.Clan.IsPlayerClan() ||
            !behavior.ConditionsHold(issueOwner, out var town) || !objects.TryGetIdWithLogging(town, out var id))
            return false;

        captured = Encoding.UTF8.GetBytes(id);
        return true;
    }
}
