using Common;
using Common.Logging;
using GameInterface.Services.BloodFeuds.Interfaces;
using HarmonyLib;
using Serilog;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.Core;
using TaleWorlds.Localization;

namespace GameInterface.Services.BloodFeuds.Patches;

/// <summary>
/// Adds the <see cref="ExecutionCampaignBehavior"/> dialog lines on clients only, and has the ransom broker refuse feuds with player clans and ask the server to settle the rest.
/// </summary>
[HarmonyPatch(typeof(ExecutionCampaignBehavior))]
internal class ExecutionCampaignBehaviorDialogPatches
{
    private static readonly ILogger Logger = LogManager.GetLogger<ExecutionCampaignBehaviorDialogPatches>();

    // Only clients get vanilla's ransom broker feud and lord_executes_player dialog lines
    [HarmonyPatch(nameof(ExecutionCampaignBehavior.OnSessionLaunched))]
    [HarmonyPrefix]
    private static bool OnSessionLaunchedPrefix() => ModInformation.IsClient;

    private const string RansomBrokerEndFeudLineId = "ransom_broker_talk_end_blood_feud";
    private const string RansomBrokerFeudClanLineId = "ransom_broker_end_feud_clan";

    [HarmonyPatch(nameof(ExecutionCampaignBehavior.OnSessionLaunched))]
    [HarmonyPostfix]
    private static void OnSessionLaunchedPostfix()
    {
        // Harmony still runs this after the prefix skips vanilla on the server, where the lines were never added
        if (ModInformation.IsServer) return;

        var sentences = Campaign.Current.ConversationManager._sentences;

        var endFeudSentence = sentences.FirstOrDefault(sentence => sentence.Id == RansomBrokerEndFeudLineId);
        if (endFeudSentence != null)
            endFeudSentence.OnClickableCondition = RansomBrokerEndFeudClickableCondition;
        else
            Logger.Error("Unable to find the {SentenceId} ransom broker line", RansomBrokerEndFeudLineId);

        var feudClanSentence = sentences.FirstOrDefault(sentence => sentence.Id == RansomBrokerFeudClanLineId);
        if (feudClanSentence != null)
            feudClanSentence.OnClickableCondition = RansomBrokerFeudClanClickableCondition;
        else
            Logger.Error("Unable to find the {SentenceId} ransom broker line", RansomBrokerFeudClanLineId);
    }

    private static bool RansomBrokerEndFeudClickableCondition(out TextObject explanation)
    {
        if (!Hero.MainHero.IsClanLeader)
        {
            explanation = GameTexts.FindText("str_coop_clan_blood_feud_leader_only");
            return false;
        }

        explanation = null;
        return true;
    }

    // Player clans end their feuds with each other by agreement in a trade
    private static bool RansomBrokerFeudClanClickableCondition(out TextObject explanation)
    {
        if (ConversationSentence.CurrentProcessedRepeatObject is Clan clan &&
            ContainerProvider.TryResolve<IBloodFeudPlayerClanInterface>(out var playerClanInterface) &&
            playerClanInterface.TryGetPlayerClan(clan, out _))
        {
            explanation = GameTexts.FindText("str_coop_blood_feud_player_clan_agreement_only");
            return false;
        }

        explanation = null;
        return true;
    }

    [HarmonyPatch(nameof(ExecutionCampaignBehavior.conversation_ransom_broker_end_feud_on_consequence))]
    [HarmonyPrefix]
    private static bool RansomBrokerEndFeudConsequencePrefix(ExecutionCampaignBehavior __instance)
    {
        if (!ContainerProvider.TryResolve<IBloodFeudClientInterface>(out var clientInterface)) return true;

        Clan selectedClan = __instance._selectedBloodFeudClan;
        if (selectedClan != null && selectedClan.HasBloodFeudWithPlayer)
        {
            clientInterface.RequestSettleBloodFeudByRansomPayment(selectedClan, ExecutionCampaignBehavior.GetBloodMoneyForPlayerToPayAgainstClan(selectedClan));
        }
        return false;
    }
}
