using GameInterface.Services.MapEventSides.Patches;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using Quest = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssueQuest;
using Choice = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssueQuest.SnareTheWealthyQuestChoice;

namespace GameInterface.Services.Issues.Quests.SnareTheWealthy;

/// <summary>Applies the dialogue choice before the sides cache their factions, and unwinds a refused start.</summary>
internal sealed class SnareTheWealthyBattleSetup
{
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
        originalGangClan = gang.ActualClan;
        originalCaravanClan = caravan.ActualClan;
    }

    public MobileParty Attacker => choice == Choice.SidedWithGang ? caravan : gang;
    public PartyBase Defender => owner.Party;
    public Quest Escort => quest;

    public bool Begin()
    {
        if (hero.PartyBelongedTo != owner || !quest.IsOngoing || !owner.IsActive || !caravan.IsActive || !gang.IsActive ||
            owner.MapEvent != null || caravan.MapEvent != null || gang.MapEvent != null) return false;

        var bandits = SnareTheWealthyEncounterHandler.FindBanditClan(owner);
        if (bandits == null) return false;

        quest._playerChoice = choice;
        caravan.ActualClan = choice == Choice.SidedWithCaravan ? caravan.Owner.SupporterOf : bandits;
        gang.ActualClan = choice == Choice.SidedWithGang ? quest.QuestGiver.SupporterOf : bandits;
        return true;
    }

    public void RollBack()
    {
        quest._playerChoice = Choice.None;
        quest._canEncounterConversationStart = false;
        caravan.ActualClan = originalCaravanClan;
        gang.ActualClan = originalGangClan;
    }

    public static void JoinThirdParty(Quest quest, MapEvent battle, MobileParty owner)
    {
        var choice = quest._playerChoice;
        if (choice == Choice.None || owner?.MapEventSide != battle.DefenderSide) return;
        var attacker = choice == Choice.SidedWithGang ? quest._caravanParty : quest._gangParty;
        if (attacker?.MapEventSide != battle.AttackerSide) return;

        var third = choice == Choice.SidedWithGang ? quest._gangParty : quest._caravanParty;
        var side = choice == Choice.BetrayedBoth ? battle.AttackerSide : battle.DefenderSide;
        if (third?.IsActive == true && third.MapEvent == null)
            MapEventSidePatches.JoinWithPlayer(third.Party, side);
    }
}
