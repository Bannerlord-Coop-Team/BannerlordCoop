using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.SaveSystem;
using Quest = SandBox.Issues.RivalGangMovingInIssueBehavior.RivalGangMovingInIssueQuest;

namespace GameInterface.Services.Issues.Quests.RivalGangMovingIn;

/// <summary>Vanilla saves only the rival party. A server can also save while the player's reserves are away.</summary>
internal sealed class RivalGangFight
{
    [SaveableField(1)] internal Quest Quest;
    [SaveableField(2)] internal Hero Owner;
    [SaveableField(3)] internal MobileParty Party;
    [SaveableField(4)] internal MobileParty Ally;
    [SaveableField(5)] internal Hero AllyHenchman;
    [SaveableField(6)] internal Hero RivalHenchman;
    [SaveableField(7)] internal List<TroopRosterElement> Troops;
    [SaveableField(8)] internal List<CharacterObject> Sent;
    [SaveableField(9)] internal Hero Engineer;
    [SaveableField(10)] internal Hero Scout;
    [SaveableField(11)] internal Hero Quartermaster;
    [SaveableField(12)] internal Hero Surgeon;
    [SaveableField(13)] internal bool AwaitingHandIn;

    private RivalGangFight() { }

    internal RivalGangFight(Quest quest, Hero owner, MobileParty party)
    {
        Quest = quest;
        Owner = owner;
        Party = party;
        Ally = quest._allyGangLeaderParty;
        AllyHenchman = quest._allyGangLeaderHenchmanHero;
        RivalHenchman = quest._rivalGangLeaderHenchmanHero;
        Troops = quest._allPlayerTroops;
        Sent = quest._sentTroops;
        Engineer = quest._partyEngineer;
        Scout = quest._partyScout;
        Quartermaster = quest._partyQuartermaster;
        Surgeon = quest._partySurgeon;
    }

    internal void BindAfterLoad()
    {
        Quest._allyGangLeaderParty = Ally;
        Quest._allyGangLeaderHenchmanHero = AllyHenchman;
        Quest._rivalGangLeaderHenchmanHero = RivalHenchman;
        Quest._allPlayerTroops = Troops ?? new List<TroopRosterElement>();
        Quest._sentTroops = Sent;
    }
}

/// <summary>Registers the pending fight data alongside the vanilla issue behavior.</summary>
public sealed class RivalGangFightSaveableTypeDefiner : SaveableTypeDefiner
{
    public RivalGangFightSaveableTypeDefiner() : base(44_484_300) { }

    public override void DefineClassTypes() => AddClassDefinition(typeof(RivalGangFight), 1);

    public override void DefineContainerDefinitions() => ConstructContainerDefinition(typeof(List<RivalGangFight>));
}
