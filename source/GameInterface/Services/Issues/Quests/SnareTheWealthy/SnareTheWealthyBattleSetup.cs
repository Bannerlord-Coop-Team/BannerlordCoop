using Common.Logging;
using GameInterface.Services.MapEventSides;
using Helpers;
using Serilog;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using Quest = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssueQuest;
using Choice = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssueQuest.SnareTheWealthyQuestChoice;

namespace GameInterface.Services.Issues.Quests.SnareTheWealthy;

/// <summary>Applies the dialogue choice before the sides cache their factions, and unwinds a refused start.</summary>
internal sealed class SnareTheWealthyBattleSetup
{
    private static readonly ILogger Logger = LogManager.GetLogger<SnareTheWealthyBattleSetup>();
    private readonly Quest quest;
    private readonly Hero hero;
    private readonly MobileParty owner;
    private readonly Choice choice;
    private readonly MobileParty gang;
    private readonly MobileParty caravan;
    private readonly Clan originalGangClan;
    private readonly Clan originalCaravanClan;

    public SnareTheWealthyBattleSetup(Quest quest, Hero hero, MobileParty owner, Choice choice)
    {
        this.quest = quest;
        this.hero = hero;
        this.owner = owner;
        this.choice = choice;
        gang = quest._gangParty;
        caravan = quest._caravanParty;
        Attacker = AttackerFor(quest, choice);
        originalGangClan = gang.ActualClan;
        originalCaravanClan = caravan.ActualClan;
    }

    public MobileParty Attacker { get; }
    public PartyBase Defender => owner.Party;
    public Quest Escort => quest;

    internal static (BattleSideEnum Caravan, BattleSideEnum Gang) SidesFor(Choice choice) => choice switch
    {
        Choice.SidedWithGang => (BattleSideEnum.Attacker, BattleSideEnum.Defender),
        Choice.SidedWithCaravan => (BattleSideEnum.Defender, BattleSideEnum.Attacker),
        Choice.BetrayedBoth => (BattleSideEnum.Attacker, BattleSideEnum.Attacker),
        _ => (BattleSideEnum.None, BattleSideEnum.None),
    };

    // The gang leads when both attack.
    public static MobileParty AttackerFor(Quest quest, Choice choice) =>
        SidesFor(choice).Gang == BattleSideEnum.Attacker ? quest._gangParty : quest._caravanParty;

    public static bool ArePartiesFree(Quest quest) =>
        quest._gangParty?.IsActive == true && quest._caravanParty?.IsActive == true &&
        quest._gangParty.MapEvent == null && quest._caravanParty.MapEvent == null;

    public static Clan FindBanditClan(MobileParty owner)
    {
        var hideout = SettlementHelper.FindNearestHideoutToMobileParty(owner, MobileParty.NavigationType.Default,
            settlement => settlement.IsActive);
        return hideout == null ? null : Clan.BanditFactions.FirstOrDefault(clan => clan.Culture == hideout.Settlement.Culture);
    }

    public bool Begin()
    {
        if (!quest.IsOngoing || hero.PartyBelongedTo != owner || !owner.IsActive || owner.MapEvent != null)
            return Refused("quest or owner no longer available");
        if (!ArePartiesFree(quest)) return Refused("caravan or gang no longer available");

        var bandits = FindBanditClan(owner);
        if (bandits == null) return Refused("no nearby bandit clan");

        quest._playerChoice = choice;
        var sides = SidesFor(choice);
        caravan.ActualClan = sides.Caravan == BattleSideEnum.Defender ? caravan.Owner.SupporterOf : bandits;
        gang.ActualClan = sides.Gang == BattleSideEnum.Defender ? quest.QuestGiver.SupporterOf : bandits;
        return true;
    }

    private bool Refused(string reason)
    {
        Logger.Warning("Refused Snare the Wealthy {Action} for {IssueId} because {Reason}",
            choice.ToAction(), quest.QuestGiver.Issue?.StringId, reason);
        return false;
    }

    public void RollBack()
    {
        quest._playerChoice = Choice.None;
        quest._canEncounterConversationStart = false;
        caravan.ActualClan = originalCaravanClan;
        gang.ActualClan = originalGangClan;
    }

    public static void JoinThirdParty(Quest quest, MapEvent battle, MobileParty owner, IScriptedPartyJoinScope joins)
    {
        var choice = quest._playerChoice;
        if (choice == Choice.None || owner?.MapEventSide != battle.DefenderSide) return;
        var attacker = AttackerFor(quest, choice);
        if (attacker?.MapEventSide != battle.AttackerSide) return;

        var sides = SidesFor(choice);
        var gangAttacks = attacker == quest._gangParty;
        var third = gangAttacks ? quest._caravanParty : quest._gangParty;
        var side = battle.GetMapEventSide(gangAttacks ? sides.Caravan : sides.Gang);
        if (third?.IsActive != true || third.MapEvent != null) return;
        using (joins.Enter(third.Party))
            third.Party.MapEventSide = side;
    }
}
