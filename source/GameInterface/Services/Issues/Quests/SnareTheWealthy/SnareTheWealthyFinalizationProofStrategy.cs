using Common.Logging;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.MapEvents.Participation;
using Serilog;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using Quest = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssueQuest;
using Choice = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssueQuest.SnareTheWealthyQuestChoice;

namespace GameInterface.Services.Issues.Quests.SnareTheWealthy;

/// <summary>Vanilla endings, including the four betrayals with different consequences.</summary>
internal enum SnareTheWealthyBranch : byte
{
    None,
    RobbedCaravan,
    LostEscort,
    SavedCaravan,
    TookEverything,
    LostWithGang,
    LostWithCaravan,
    LostAgainstBoth,
}

/// <summary>Only an observed battle result or joining an army can authorize a branch.</summary>
internal class SnareTheWealthyFinalizationProofStrategy : IFinalizationProofStrategy
{
    private static readonly ILogger Logger = LogManager.GetLogger<SnareTheWealthyFinalizationProofStrategy>();
    private readonly IRetreatedMapEventPartyTracker retreats;

    public SnareTheWealthyFinalizationProofStrategy(IRetreatedMapEventPartyTracker retreats) => this.retreats = retreats;

    public bool TryRunBranch(QuestBase quest, byte proof)
    {
        if (!(quest is Quest escort)) return false;

        // Battles end on the server before the owner's listener could send a result back.
        var owner = Hero.MainHero.PartyBelongedTo;
        if (escort.IsOngoing && escort._caravanParty != null && owner?.Army != null &&
            proof == (byte)SnareTheWealthyBranch.LostEscort)
            escort.OnFail1();
        else
            Logger.Warning("Skipping late Snare the Wealthy branch {Branch} for {QuestId}", proof, quest.StringId);
        return true;
    }

    public void BattleEnded(Quest quest, MapEvent battle, bool ownerJoined)
    {
        var caravan = quest._caravanParty;
        if (caravan == null || (!ownerJoined && caravan.MapEvent != battle)) return;

        var owner = Hero.MainHero.PartyBelongedTo;
        var gang = quest._gangParty;
        BattleSideEnum SideOf(MobileParty party) => party?.MapEvent == battle ? party.Party.Side : BattleSideEnum.None;
        var ally = quest._playerChoice == Choice.SidedWithGang ? gang : caravan;
        var allySurvived = quest._playerChoice == Choice.BetrayedBoth ||
            (ally?.IsActive == true && ally.Party.NumberOfAllMembers > 0);
        var ownerStillFighting = ownerJoined && owner?.IsActive == true && owner.Party.NumberOfAllMembers > 0 &&
            !retreats.IsRetreated(battle, owner.Party);

        switch (Classify(quest._playerChoice, SideOf(owner), SideOf(caravan), SideOf(gang),
            battle.WinningSide, ownerStillFighting, allySurvived))
        {
            case SnareTheWealthyBranch.RobbedCaravan: quest.OnSuccess1(); break;
            case SnareTheWealthyBranch.LostEscort: quest.OnFail1(); break;
            case SnareTheWealthyBranch.SavedCaravan: quest.OnFail2(); break;
            case SnareTheWealthyBranch.TookEverything: quest.OnFail3(); break;
            case SnareTheWealthyBranch.LostWithGang: quest.OnFail4(); break;
            case SnareTheWealthyBranch.LostWithCaravan: quest.OnFail5(); break;
            case SnareTheWealthyBranch.LostAgainstBoth: quest.OnFail6(); break;
        }
    }

    internal static SnareTheWealthyBranch Classify(Choice choice, BattleSideEnum owner, BattleSideEnum caravan,
        BattleSideEnum gang, BattleSideEnum winner, bool ownerStillFighting, bool allySurvived)
    {
        if (caravan == BattleSideEnum.None || gang == BattleSideEnum.None)
            return SnareTheWealthyBranch.LostEscort;

        var won = ownerStillFighting && owner == BattleSideEnum.Defender && winner == owner && allySurvived;
        switch (choice)
        {
            case Choice.SidedWithGang:
                return won && gang == owner && caravan != owner
                    ? SnareTheWealthyBranch.RobbedCaravan : SnareTheWealthyBranch.LostWithGang;
            case Choice.SidedWithCaravan:
                return won && caravan == owner && gang != owner
                    ? SnareTheWealthyBranch.SavedCaravan : SnareTheWealthyBranch.LostWithCaravan;
            case Choice.BetrayedBoth:
                return won && gang != owner && caravan != owner
                    ? SnareTheWealthyBranch.TookEverything : SnareTheWealthyBranch.LostAgainstBoth;
            default:
                return SnareTheWealthyBranch.LostEscort;
        }
    }
}
