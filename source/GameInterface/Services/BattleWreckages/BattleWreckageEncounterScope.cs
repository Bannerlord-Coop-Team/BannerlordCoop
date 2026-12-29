using GameInterface.Services.BattleWreckages.Data;
using GameInterface.Services.Heroes.Patches;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.BattleWreckages;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Localization;

namespace GameInterface.Services.BattleWreckages;

/// <summary>
/// Lends a player's encounter to vanilla's single main hero wreckage fields, and their hero and party to MainHero and MainParty.
/// Disposing puts back the empty state the host keeps, because these fields go into the server's save
/// </summary>
internal sealed class BattleWreckageEncounterScope : IDisposable
{
    private readonly BattleWreckageCampaignBehavior behavior;
    private readonly MainHeroSubstitutionScope mainHeroScope;
    private readonly ItemRoster behaviorLootedItems;
    private readonly TroopRoster behaviorLootedTroops;
    private readonly List<TextObject> behaviorConsequenceExplanations;

    // What the roll loots, still readable after Dispose hands the host's own rosters back
    public ItemRoster LootedItems { get; } = new ItemRoster();
    public TroopRoster LootedTroops { get; } = new TroopRoster();
    public List<TextObject> ConsequenceExplanations { get; } = new List<TextObject>();

    public BattleWreckageEncounterScope(BattleWreckageCampaignBehavior behavior, Hero hero, BattleWreckage battleWreckage)
    {
        this.behavior = behavior;
        mainHeroScope = new MainHeroSubstitutionScope(hero, hero.PartyBelongedTo);

        behavior._encounteredBattleWreckage = battleWreckage;

        // Plain rosters aren't registered, so the loot stays off the network until the results message sends it
        behaviorLootedItems = behavior._lootedItems;
        behaviorLootedTroops = behavior._lootedTroops;
        behaviorConsequenceExplanations = behavior._consequenceExplanations;
        behavior._lootedItems = LootedItems;
        behavior._lootedTroops = LootedTroops;
        behavior._consequenceExplanations = ConsequenceExplanations;
        behavior._lootedGoldAmount = 0;
    }

    public BattleWreckageEncounterScope(BattleWreckageCampaignBehavior behavior, BattleWreckageEncounter encounter)
        : this(behavior, encounter.Hero, encounter.BattleWreckage)
    {
        behavior._currentOverriddenConsequenceId = encounter.OverriddenConsequenceId;
        behavior._isOverriddenConsequenceAccepted = encounter.IsOverriddenConsequenceAccepted;
        behavior._recoverTroopCountsToAdd = encounter.RecoverTroopCountsToAdd;
        behavior._requiredInvestigationDuration = encounter.RequiredInvestigationDuration;
    }

    public void Dispose()
    {
        behavior._encounteredBattleWreckage = null;
        behavior._currentOverriddenConsequenceId = string.Empty;
        behavior._isOverriddenConsequenceAccepted = false;
        behavior._recoverTroopCountsToAdd = 0;
        behavior._requiredInvestigationDuration = CampaignTime.Zero;
        behavior._lootedItems = behaviorLootedItems;
        behavior._lootedTroops = behaviorLootedTroops;
        behavior._consequenceExplanations = behaviorConsequenceExplanations;
        behavior._lootedGoldAmount = 0;
        behavior._selectedConsequences.Clear();

        mainHeroScope.Dispose();
    }
}
