using Common.Logging;
using GameInterface.Services.Issues.Framework.Interface;
using Serilog;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.Core;
using Quest = TaleWorlds.CampaignSystem.Issues.LandlordNeedsAccessToVillageCommonsIssueBehavior.LandlordNeedsAccessToVillageCommonsIssueQuest;

namespace GameInterface.Services.Issues.Quests.LandlordNeedsAccessToVillageCommons;

/// <summary>Choices that end the conversation without a battle.</summary>
internal enum LandlordNeedsAccessToVillageCommonsBranch : byte
{
    VillagersSurrender = 1,
    AcceptCounterOffer = 2,
}

/// <summary>Resolves the rival conversation as the owner, leaving PlayerEncounter on the client.</summary>
internal class LandlordNeedsAccessToVillageCommonsFinalizationProofStrategy : IFinalizationProofStrategy,
    IOwnerPartyRequiredFinalizationProofStrategy
{
    private static readonly ILogger Logger = LogManager.GetLogger<LandlordNeedsAccessToVillageCommonsFinalizationProofStrategy>();

    public bool TryRunBranch(QuestBase quest, byte proof)
    {
        if (!(quest is Quest escort)) return false;
        var rival = escort._rivalMobileParty;
        var owner = Hero.MainHero.PartyBelongedTo;
        var arePartiesActive = rival?.IsActive == true && escort._herdersMobileParty?.IsActive == true;
        var isFighting = rival?.MapEvent != null || owner.MapEvent != null;
        if (!escort.IsOngoing || !arePartiesActive || isFighting)
        {
            Logger.Warning("Skipping late pasture conversation for {QuestId}", escort.StringId);
            return true;
        }

        // Vanilla writes both logs after completion, too late for the ending journal snapshot.
        switch ((LandlordNeedsAccessToVillageCommonsBranch)proof)
        {
            case LandlordNeedsAccessToVillageCommonsBranch.VillagersSurrender:
                if (!escort.RivalPartySurrenderOnCondition())
                {
                    Logger.Warning("The owner no longer has enough healthy troops for surrender in {QuestId}", escort.StringId);
                    return true;
                }
                escort.AddLog(escort.SuccessWitHVillagerSurrenderQuestLogText);
                escort.CompleteQuestWithSuccess();
                return true;

            case LandlordNeedsAccessToVillageCommonsBranch.AcceptCounterOffer:
                ChangeRelationAction.ApplyPlayerRelation(escort._headmanNotable, 3);
                TraitLevelingHelper.OnIssueSolvedThroughBetrayal(escort._headmanNotable, new[]
                {
                    new Tuple<TraitObject, int>(DefaultTraits.Honor, -30),
                    new Tuple<TraitObject, int>(DefaultTraits.Mercy, 20)
                });
                escort.CompleteQuestWithFail(escort.FailWithCounterOfferLogText);
                return true;

            default:
                return false;
        }
    }
}
