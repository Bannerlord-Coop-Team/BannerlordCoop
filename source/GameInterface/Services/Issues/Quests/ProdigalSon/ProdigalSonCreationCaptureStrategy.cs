using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using System;
using System.IO;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using Issue = SandBox.Issues.ProdigalSonIssueBehavior.ProdigalSonIssue;

namespace GameInterface.Services.Issues.Quests.ProdigalSon;

/// <summary>Supplies the server's exact house to the constructor before it reserves a location.</summary>
internal sealed class ProdigalSonCreationCaptureStrategy : ICreationCaptureStrategy
{
    private readonly IObjectManager objects;

    public ProdigalSonCreationCaptureStrategy(IObjectManager objects) => this.objects = objects;

    internal Location CapturedHouse { get; private set; }

    public byte[] Capture(IssueBase issue)
    {
        var offer = (Issue)issue;
        return Write(offer._prodigalSon, offer._targetHero, offer._targetHouse);
    }

    private byte[] Write(Hero son, Hero leader, Location house)
    {
        if (!objects.TryGetIdWithLogging(son, out var sonId) ||
            !objects.TryGetIdWithLogging(leader, out var leaderId) ||
            !objects.TryGetIdWithLogging(house, out var houseId))
            throw new InvalidOperationException("The son, gang leader and house must be registered");

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(sonId);
        writer.Write(leaderId);
        writer.Write(houseId);
        return stream.ToArray();
    }

    public IssueBase CreateIssue(Hero issueOwner, byte[] captured)
    {
        using var reader = new BinaryReader(new MemoryStream(captured));
        if (!objects.TryGetObjectWithLogging<Hero>(reader.ReadString(), out var son) ||
            !objects.TryGetObjectWithLogging<Hero>(reader.ReadString(), out var leader) ||
            !objects.TryGetObjectWithLogging<Location>(reader.ReadString(), out var house))
            throw new InvalidDataException("Could not resolve the son, gang leader or house");

        // Creation runs on the game thread. The issue stores the house itself from here on.
        var previous = CapturedHouse;
        CapturedHouse = house;
        try
        {
            return new Issue(issueOwner, son, leader);
        }
        finally
        {
            CapturedHouse = previous;
        }
    }

    public void ApplyAfterCreation(IssueBase issue, byte[] captured)
    {
    }

    public bool TryBuildDebugCapture(Hero issueOwner, out byte[] captured)
    {
        captured = null;
        if (!issueOwner.IsLord || issueOwner.Clan == null) return false;

        var son = issueOwner.Clan.AliveLords.FirstOrDefault(hero => hero != issueOwner && hero.IsActive && hero.Age < 35f &&
            !hero.IsFemale && !hero.IsPrisoner && hero.PartyBelongedTo == null && hero.CurrentSettlement != null &&
            hero.GovernorOf == null && hero.CanHaveCampaignIssues());
        if (son == null) return false;

        foreach (var town in Town.AllTowns.OrderByDescending(t => t.Settlement.StringId == "town_ES1"))
        {
            var settlement = town.Settlement;
            if (settlement == issueOwner.CurrentSettlement || settlement.MapFaction != issueOwner.MapFaction) continue;
            var leader = settlement.HeroesWithoutParty.FirstOrDefault(h => h.IsGangLeader && h.CanHaveCampaignIssues());
            var house = settlement.LocationComplex.GetListOfLocations().FirstOrDefault(l => l.CanBeReserved && !l.IsReserved);
            if (leader == null || house == null) continue;

            captured = Write(son, leader, house);
            return true;
        }
        return false;
    }
}
