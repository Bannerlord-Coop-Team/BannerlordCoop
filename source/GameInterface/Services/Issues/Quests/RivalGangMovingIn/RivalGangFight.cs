using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.SaveSystem;
using Quest = SandBox.Issues.RivalGangMovingInIssueBehavior.RivalGangMovingInIssueQuest;

namespace GameInterface.Services.Issues.Quests.RivalGangMovingIn;

/// <summary>Vanilla saves only the rival party. Keep the remaining references for cleanup after a restart.</summary>
internal sealed class RivalGangFight
{
    [SaveableField(1)] internal Quest Quest;
    [SaveableField(4)] internal MobileParty Ally;
    [SaveableField(5)] internal Hero AllyHenchman;
    [SaveableField(6)] internal Hero RivalHenchman;

    internal readonly Hero Owner;
    internal readonly MobileParty Party;
    internal bool AwaitingHandIn;

    private RivalGangFight() { }

    internal RivalGangFight(Quest quest, Hero owner, MobileParty party)
    {
        Quest = quest;
        Owner = owner;
        Party = party;
        Ally = quest._allyGangLeaderParty;
        AllyHenchman = quest._allyGangLeaderHenchmanHero;
        RivalHenchman = quest._rivalGangLeaderHenchmanHero;
    }

    internal void BindAfterLoad()
    {
        Quest._allyGangLeaderParty = Ally;
        Quest._allyGangLeaderHenchmanHero = AllyHenchman;
        Quest._rivalGangLeaderHenchmanHero = RivalHenchman;
    }
}

/// <summary>Registers the temporary gang references for save cleanup.</summary>
public sealed class RivalGangFightSaveableTypeDefiner : SaveableTypeDefiner
{
    public RivalGangFightSaveableTypeDefiner() : base(44_484_300) { }

    public override void DefineClassTypes() => AddClassDefinition(typeof(RivalGangFight), 1);

    public override void DefineContainerDefinitions() => ConstructContainerDefinition(typeof(List<RivalGangFight>));
}
