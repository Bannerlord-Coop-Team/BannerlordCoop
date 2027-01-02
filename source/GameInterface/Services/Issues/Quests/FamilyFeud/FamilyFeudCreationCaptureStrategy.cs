using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using SandBox.Issues;
using System;
using System.IO;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Settlements;
using Issue = SandBox.Issues.FamilyFeudIssueBehavior.FamilyFeudIssue;

namespace GameInterface.Services.Issues.Quests.FamilyFeud;

/// <summary>Keep both villages' choices even when clients list the notables in a different order.</summary>
internal sealed class FamilyFeudCreationCaptureStrategy : ICreationCaptureStrategy
{
    private readonly IObjectManager objects;

    public FamilyFeudCreationCaptureStrategy(IObjectManager objects) => this.objects = objects;

    public byte[] Capture(IssueBase issue)
    {
        var feud = (Issue)issue;
        return Write(feud._targetNotable, feud._targetVillage, feud.CounterOfferHero);
    }

    private byte[] Write(Hero notable, Settlement village, Hero counterOffer)
    {
        var otherId = string.Empty;
        if (!objects.TryGetIdWithLogging(notable, out var notableId) ||
            !objects.TryGetIdWithLogging(village, out var villageId) ||
            (counterOffer != null && !objects.TryGetIdWithLogging(counterOffer, out otherId)))
            throw new InvalidOperationException("Family Feud participants must be registered");

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(otherId);
        writer.Write(notableId);
        writer.Write(villageId);
        return stream.ToArray();
    }

    public IssueBase CreateIssue(Hero issueOwner, byte[] captured)
    {
        using var reader = new BinaryReader(new MemoryStream(captured));
        reader.ReadString(); // AfterIssueCreation picks the counter-offer hero again.
        if (!objects.TryGetObjectWithLogging<Hero>(reader.ReadString(), out var notable) ||
            !objects.TryGetObjectWithLogging<Settlement>(reader.ReadString(), out var village))
            throw new InvalidDataException("Missing Family Feud target");
        return new Issue(issueOwner, notable, village);
    }

    public void ApplyAfterCreation(IssueBase issue, byte[] captured)
    {
        using var reader = new BinaryReader(new MemoryStream(captured));
        var id = reader.ReadString();
        Hero other = null;
        if (id.Length != 0 && !objects.TryGetObjectWithLogging(id, out other))
            throw new InvalidDataException("Missing Family Feud counter-offer hero");
        ((Issue)issue).CounterOfferHero = other;
    }

    public bool TryBuildDebugCapture(Hero issueOwner, out byte[] captured)
    {
        captured = null;
        if (!issueOwner.IsRuralNotable || issueOwner.CurrentSettlement?.Village?.Bound?.Town == null) return false;
        var behavior = Campaign.Current.GetCampaignBehavior<FamilyFeudIssueBehavior>();
        if (!behavior.ConditionsHold(issueOwner, out var village, out var notable)) return false;

        // The server's CreateNewIssue runs AfterCreation before broadcasting Capture.
        captured = Write(notable, village, null);
        return true;
    }
}
