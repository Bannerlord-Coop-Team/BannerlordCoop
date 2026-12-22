using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Clans.Extensions;
using GameInterface.Services.ObjectManager;
using System.IO;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using Issue = TaleWorlds.CampaignSystem.Issues.LordsNeedsTutorIssueBehavior.LordsNeedsTutorIssue;

namespace GameInterface.Services.Issues.Quests.LordsNeedsTutor;

internal sealed class LordsNeedsTutorCreationCaptureStrategy : ICreationCaptureStrategy
{
    private readonly IObjectManager objectManager;
    public LordsNeedsTutorCreationCaptureStrategy(IObjectManager objectManager) => this.objectManager = objectManager;

    public byte[] Capture(IssueBase issue)
    {
        return CapturePupil(((Issue)issue)._youngHero);
    }

    internal byte[] CapturePupil(Hero pupil)
    {
        if (!objectManager.TryGetIdWithLogging(pupil, out var pupilId))
            throw new InvalidDataException("Tutor quest pupil is not registered.");
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(pupilId);
        return stream.ToArray();
    }

    public IssueBase CreateIssue(Hero issueOwner, byte[] captured)
    {
        using var reader = new BinaryReader(new MemoryStream(captured));
        var pupilId = reader.ReadString();
        if (!objectManager.TryGetObjectWithLogging<Hero>(pupilId, out var pupil))
            throw new InvalidDataException("Tutor issue references an unknown pupil");
        return new Issue(issueOwner, pupil);
    }

    public void ApplyAfterCreation(IssueBase issue, byte[] captured) { }

    public bool TryBuildDebugCapture(Hero issueOwner, out byte[] captured)
    {
        captured = null;
        if (issueOwner.Clan.IsPlayerClan()) return false;
        var behavior = Campaign.Current.GetCampaignBehavior<LordsNeedsTutorIssueBehavior>();
        if (behavior == null || !behavior.ConditionsHold(issueOwner, out var pupil)) return false;
        captured = CapturePupil(pupil);
        return true;
    }
}
