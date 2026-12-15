using Common;
using Common.Logging;
using Common.Network;
using Common.Util;
using GameInterface.Localization;
using GameInterface.Policies;
using GameInterface.Services.Barters.Messages;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.ObjectManager;
using HarmonyLib;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.BarterSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Conversation.Persuasion;
using TaleWorlds.CampaignSystem.BarterSystem.Barterables;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Siege;
using TaleWorlds.Core;
using TaleWorlds.Localization;

namespace GameInterface.Services.Barters.Patches;

[HarmonyPatch(typeof(BarterManager))]
internal static class LordBarterPatch
{
    private static TextObject UnsendableMessage => new TextObject("{=str_coop_barter_lord_unsendable}Unable to send the lord barter to the server.");
    private static TextObject TermSetToZeroText => new TextObject("{=str_coop_barter_term_set_to_zero}The offered {TERM} is set to 0.");
    private static TextObject TermCannotBeSentText => new TextObject("{=str_coop_barter_term_cannot_be_sent}The offered {TERM} cannot be sent.");
    private static readonly ILogger Logger = LogManager.GetLogger(typeof(LordBarterPatch));
    private static BarterData authorizedBarter;
    private static TextObject authorizationFailure;
    private static bool requestPending;
    private static bool pendingUiActive;
    private static string pendingRequestId;
    private static string pendingTargetHeroId;
    private static PeaceConversationContext pendingContext;
    private static string pendingContextId;
    private static LordBarterKind pendingKind;

    [HarmonyPatch(nameof(BarterManager.BeginPlayerBarter))]
    [HarmonyPostfix]
    internal static void BeginPlayerBarterPostfix(BarterData args)
    {
        if (ModInformation.IsServer || CallOriginalPolicy.IsOriginalAllowed() || args == null) return;
        if (requestPending)
        {
            if (args != authorizedBarter)
                pendingUiActive = false;
            return;
        }

        if (authorizedBarter != null)
            CancelAuthorization();
        authorizationFailure = null;

        if (args.OffererHero == null ||
            !args.OffererHero.IsControlledByThisInstance() ||
            !TryGetKind(args, out var kind))
        {
            return;
        }

        if (!TryAuthorize(args, kind, out var failure))
        {
            authorizationFailure = failure;
            Logger.Warning("Lord barter with {TargetHero} was not authorized: {Reason}", args.OtherHero?.StringId, failure?.ToString());
        }
    }

    [HarmonyPatch(nameof(BarterManager.ApplyAndFinalizePlayerBarter))]
    [HarmonyPrefix]
    internal static bool ApplyAndFinalizePlayerBarterPrefix(Hero offererHero, BarterData barterData)
    {
        if (ModInformation.IsServer || CallOriginalPolicy.IsOriginalAllowed() ||
            offererHero == null || !offererHero.IsControlledByThisInstance() || !TryGetKind(barterData, out _))
            return true;

        if (requestPending) return false;

        if (authorizedBarter != barterData ||
            string.IsNullOrEmpty(pendingRequestId) ||
            !ContainerProvider.TryResolve<IObjectManager>(out var objectManager) ||
            !ContainerProvider.TryResolve<INetwork>(out var network))
        {
            TextObject message = UnsendableMessage;
            if (authorizationFailure != null)
                message = SharedTexts.HeadlineWithDetail(UnsendableMessage, authorizationFailure);
            InformationText.Show(message);
            return false;
        }

        if (!TryCreateTerms(barterData.GetOfferedBarterables(), objectManager, out var terms, out var failedTerm))
        {
            Logger.Warning(
                "Lord barter with {TargetHero} has a term that cannot be sent: {TermType} amount={Amount} owner={Owner}",
                barterData.OtherHero?.StringId,
                failedTerm?.GetType().Name,
                failedTerm?.CurrentAmount,
                failedTerm?.OriginalOwner?.StringId);
            TextObject message = SharedTexts.HeadlineWithDetail(UnsendableMessage, DescribeTermFailure(failedTerm));
            InformationText.Show(message);
            return false;
        }

        requestPending = true;
        pendingUiActive = true;
        network.SendAll(new NetworkRequestLordBarter(
            pendingTargetHeroId,
            pendingContext,
            pendingContextId,
            pendingKind,
            terms.ToArray(),
            pendingRequestId,
            CollectDefectionPersuasionOutcomes(pendingKind, barterData?.OtherHero)));
        return false;
    }

    // A client that wins the recruitment persuasion gains no Charm XP: the XP writes are blocked
    // client-side (GainRawXpPatch/SetSkillXpPatch/ChangeSkillLevelPatch) and the server never runs
    // the dialogue, so it was simply lost. Ship the per-attempt outcomes so the server can award it.
    //
    // Vanilla re-awards every surviving successful attempt against this lord (the list keeps them until
    // the lord defects), so we reproduce that rather than sending just this conversation's - but
    // cap it, because the list is client-owned. 8 = one clean conversation's 4 reservation types,
    // doubled.
    internal const int MaxDefectionPersuasionOutcomes = 8;

    private static DefectionPersuasionOutcome[] CollectDefectionPersuasionOutcomes(
        LordBarterKind kind, Hero conversationHero)
    {
        if (kind != LordBarterKind.JoinKingdomAsClan || conversationHero == null)
            return Array.Empty<DefectionPersuasionOutcome>();

        var behavior = Campaign.Current?.GetCampaignBehavior<LordDefectionCampaignBehavior>();
        var attempts = behavior?._previousDefectionPersuasionAttempts;
        if (attempts == null) return Array.Empty<DefectionPersuasionOutcome>();

        var outcomes = new List<DefectionPersuasionOutcome>();
        foreach (var attempt in attempts)
        {
            if (attempt.PersuadedHero != conversationHero) continue;
            if (attempt.Result != PersuasionOptionResult.Success &&
                attempt.Result != PersuasionOptionResult.CriticalSuccess) continue;
            if (attempt.Args == null) continue;
            if (outcomes.Count == MaxDefectionPersuasionOutcomes) break;

            outcomes.Add(new DefectionPersuasionOutcome(
                (int)attempt.Result,
                (int)attempt.Args.ArgumentStrength));
        }

        return outcomes.ToArray();
    }

    [HarmonyPatch(nameof(BarterManager.CancelAndFinalizePlayerBarter))]
    [HarmonyPrefix]
    private static bool CancelAndFinalizePlayerBarterPrefix(BarterData barterData)
    {
        if (barterData != authorizedBarter) return true;
        if (requestPending) return false;
        CancelAuthorization();
        return true;
    }

    internal static void CompleteRequest(NetworkLordBarterResult result, IBarterClientPresentation presentation)
    {
        if (!requestPending ||
            authorizedBarter == null ||
            result.RequestId != pendingRequestId ||
            result.ContextId != pendingContextId)
            return;

        var barter = authorizedBarter;
        var context = pendingContext;
        var kind = pendingKind;
        var shouldCompleteUi = pendingUiActive;
        if (!result.Accepted)
        {
            requestPending = false;
            pendingUiActive = false;
            var fallback = new TextObject("{=str_coop_barter_lord_server_rejected}The server rejected the lord barter.");
            TextObject reason = LiteralText.OrFallback(result.Reason, fallback);
            InformationText.Show(reason);
            return;
        }

        ClearPendingRequest();
        if (shouldCompleteUi && BarterManager.Instance != null)
        {
            BarterManager.Instance.LastBarterIsAccepted = true;
            BarterManager.Instance.Close();
        }

        try
        {
            presentation.SynchronizeMainHeroGold(result.PlayerGold);
            if (shouldCompleteUi && BarterManager.Instance != null)
                BarterManager.Instance.HandleHeroCooldown(barter.OtherHero);
            if (shouldCompleteUi && IsSafePassageEncounterConclusion(kind, context, barter))
                ApplySafePassageAftermath(barter);
        }
        catch
        {
            // The authoritative result has already closed the barter UI.
        }

        if (shouldCompleteUi)
        {
            TrySetConclusionLine(kind);
            ContinueConversationIfInProgress();
        }

        MBInformationManager.AddQuickInformation(GameTexts.FindText("str_offer_accepted"));
    }

    /// <summary>
    /// Whether this accepted barter is the safe passage that ends the encounter the player is
    /// standing in, rather than one agreed elsewhere.
    /// </summary>
    private static bool IsSafePassageEncounterConclusion(
        LordBarterKind kind, PeaceConversationContext context, BarterData barter)
    {
        return kind == LordBarterKind.SafePassage &&
               context == PeaceConversationContext.MapParty &&
               PlayerEncounter.Current != null &&
               barter.OtherParty == MobileParty.ConversationParty?.Party;
    }

    /// <summary>
    /// Leaves the encounter the safe passage just bought: the seller stops being attackable, and a
    /// siege the player was party to is finalized rather than simply walked away from.
    /// </summary>
    private static void ApplySafePassageAftermath(BarterData barter)
    {
        var siegeEvent = barter.OtherParty?.SiegeEvent;
        var mainParty = MobileParty.MainParty;

        using (new AllowedThread())
        {
            var faction = barter.OtherParty.MapFaction;
            if (faction != null)
                faction.NotAttackableByPlayerUntilTime = CampaignTime.DaysFromNow(5f);
        }

        if (siegeEvent != null &&
            siegeEvent.BesiegerCamp.HasInvolvedPartyForEventType(barter.OtherParty) &&
            siegeEvent.BesiegedSettlement.HasInvolvedPartyForEventType(PartyBase.MainParty))
        {
            using (new AllowedThread())
            {
                Campaign.Current.GameMenuManager.SetNextMenu("menu_siege_safe_passage_accepted");
                PlayerSiege.FinalizePlayerSiege();
            }

            return;
        }

        PlayerEncounter.LeaveEncounter = true;
        if (mainParty.SiegeEvent != null &&
            mainParty.SiegeEvent.BesiegerCamp.HasInvolvedPartyForEventType(PartyBase.MainParty))
        {
            mainParty.BesiegerCamp = null;
        }
    }

    private static void ContinueConversationIfInProgress()
    {
        if (Campaign.Current?.ConversationManager?.IsConversationInProgress != true) return;

        try
        {
            Campaign.Current.ConversationManager.ContinueConversation();
        }
        catch
        {
            // The authoritative result has already closed the barter UI.
        }
    }

    internal static void ClearPendingRequest()
    {
        authorizedBarter = null;
        authorizationFailure = null;
        requestPending = false;
        pendingUiActive = false;
        pendingRequestId = null;
        pendingTargetHeroId = null;
        pendingContext = default;
        pendingContextId = null;
        pendingKind = default;
    }

    private static bool TryGetKind(BarterData barterData, out LordBarterKind kind)
    {
        kind = default;
        if (barterData?.OtherHero == null || barterData.OtherHero.IsPlayerHero() ||
            barterData.GetOfferedBarterables().OfType<PeaceBarterable>().Any() ||
            barterData.GetOfferedBarterables().OfType<MarriageBarterable>().Any())
            return false;

        var offered = barterData.GetOfferedBarterables();
        if (offered.OfType<JoinKingdomAsClanBarterable>().Any())
            kind = LordBarterKind.JoinKingdomAsClan;
        else if (offered.OfType<SafePassageBarterable>().Any())
        {
            if (barterData.OtherParty?.MobileParty?.IsBandit == true) return false;
            kind = LordBarterKind.SafePassage;
        }
        else
            kind = LordBarterKind.Generic;
        return true;
    }

    private static bool TryAuthorize(BarterData barterData, LordBarterKind kind, out TextObject failure)
    {
        failure = null;
        if (!ContainerProvider.TryResolve<IObjectManager>(out var objectManager) ||
            !ContainerProvider.TryResolve<INetwork>(out var network))
        {
            return false;
        }

        if (!objectManager.TryGetId(barterData.OtherHero, out var targetHeroId))
        {
            failure = new TextObject("{=str_coop_barter_lord_unidentified}This lord could not be identified.");
            return false;
        }

        if (!TryGetConversationContext(barterData, objectManager, out var context, out var contextId))
        {
            var otherHero = barterData.OtherHero;
            failure = new TextObject("{=str_coop_barter_lord_conversation_unidentified}The conversation with this lord could not be identified.");
            Logger.Warning(
                "Lord barter context unresolved: prisoner={IsPrisoner} captor={Captor} offererParty={OffererParty} " +
                "otherParty={OtherParty} settlement={Settlement} lordSettlement={LordSettlement} location={Location}",
                otherHero.IsPrisoner,
                otherHero.PartyBelongedToAsPrisoner?.Id,
                barterData.OffererParty?.Id,
                barterData.OtherParty?.Id,
                barterData.OffererParty?.MobileParty?.CurrentSettlement?.StringId,
                otherHero.CurrentSettlement?.StringId,
                CampaignMission.Current?.Location?.StringId);
            return false;
        }

        authorizedBarter = barterData;
        pendingRequestId = Guid.NewGuid().ToString("N");
        pendingTargetHeroId = targetHeroId;
        pendingContext = context;
        pendingContextId = contextId;
        pendingKind = kind;
        string targetKingdomId = null;
        if (kind == LordBarterKind.JoinKingdomAsClan)
        {
            var joinKingdom = barterData.GetOfferedBarterables()
                .OfType<JoinKingdomAsClanBarterable>()
                .FirstOrDefault();
            if (joinKingdom?.TargetKingdom == null ||
                !objectManager.TryGetId(joinKingdom.TargetKingdom, out targetKingdomId))
            {
                ClearPendingRequest();
                failure = new TextObject("{=str_coop_barter_lord_kingdom_unidentified}The kingdom this lord would join could not be identified.");
                Logger.Warning("Lord barter target kingdom {Kingdom} has no network id", joinKingdom?.TargetKingdom?.StringId);
                return false;
            }
        }
        network.SendAll(new NetworkAuthorizeLordBarter(
            pendingRequestId,
            targetHeroId,
            context,
            contextId,
            kind,
            targetKingdomId));
        return true;
    }

    private static void CancelAuthorization()
    {
        var requestId = pendingRequestId;
        ClearPendingRequest();
        if (!string.IsNullOrEmpty(requestId) && ContainerProvider.TryResolve<INetwork>(out var network))
            network.SendAll(new NetworkCancelLordBarterAuthorization(requestId));
    }

    private static void TrySetConclusionLine(LordBarterKind kind)
    {
        try
        {
            var textId = kind == LordBarterKind.JoinKingdomAsClan
                ? "str_defect_barter_agreed"
                : "str_barter_agreed";
            var conclusion = Campaign.Current?.ConversationManager?
                .FindMatchingTextOrNull(textId, CharacterObject.OneToOneConversationCharacter);
            if (conclusion != null)
                MBTextManager.SetTextVariable("BARTER_CONCLUSION_LINE", conclusion);
        }
        catch
        {
            // The authoritative result has already closed the barter UI.
        }
    }

    internal static bool TryGetConversationContext(BarterData barterData, IObjectManager manager, out PeaceConversationContext context, out string contextId)
    {
        // First, because vanilla opens the prisoner barter with no OtherParty, and a party screen talk
        // sets no location, so no branch below would match it.
        var captor = barterData.OtherHero?.PartyBelongedToAsPrisoner;
        if (barterData.OtherHero?.IsPrisoner == true &&
            captor != null &&
            captor == barterData.OffererParty &&
            manager.TryGetId(captor, out contextId))
        {
            context = PeaceConversationContext.PlayerPartyPrisoner;
            return true;
        }

        var location = CampaignMission.Current?.Location;
        if (location != null && manager.TryGetId(location, out contextId))
        {
            context = PeaceConversationContext.Location;
            return true;
        }

        // Settlement BEFORE map party, and the order matters. A lord's party stays IsActive while the
        // lord is inside a settlement - IsActive is only cleared by RemoveParty, captivity and load -
        // so checking the map party first classifies every settlement-menu barter as MapParty. The
        // server then demands a conversation hold that a settlement menu never acquires, and rejects
        // the barter. This cannot steal an ordinary map conversation, because it requires BOTH sides
        // to be inside the SAME settlement, and a party talking on the map has no CurrentSettlement.
        var settlement = barterData.OffererParty?.MobileParty?.CurrentSettlement;
        if (settlement != null &&
            barterData.OtherHero?.CurrentSettlement == settlement &&
            manager.TryGetId(settlement, out contextId))
        {
            context = PeaceConversationContext.Settlement;
            return true;
        }

        if (barterData.OtherParty?.MobileParty?.IsActive == true && manager.TryGetId(barterData.OtherParty, out contextId))
        {
            context = PeaceConversationContext.MapParty;
            return true;
        }

        context = default;
        contextId = null;
        return false;
    }

    private static bool TryCreateTerms(IEnumerable<Barterable> barterables, IObjectManager manager, out List<PeaceBarterTerm> terms, out Barterable failedTerm)
    {
        terms = new List<PeaceBarterTerm>();
        failedTerm = null;
        foreach (var barterable in barterables)
        {
            if (barterable is SafePassageBarterable || barterable is NoAttackBarterable || barterable is JoinKingdomAsClanBarterable)
                continue;
            // Vanilla lets a side with no gold offer its gold, capped at 0; it moves nothing.
            if (barterable is GoldBarterable { CurrentAmount: 0 })
                continue;
            if (barterable == null || barterable.CurrentAmount <= 0 || !manager.TryGetId(barterable.OriginalOwner, out var ownerId) ||
                !TryCreateTerm(barterable, ownerId, manager, out var term))
            {
                failedTerm = barterable;
                return false;
            }

            terms.Add(term);
        }
        return true;
    }

    private static TextObject DescribeTermFailure(Barterable barterable)
    {
        var term = barterable switch
        {
            GoldBarterable => new TextObject("{=str_coop_barter_term_gold}gold"),
            ItemBarterable => new TextObject("{=str_coop_barter_term_item}item"),
            FiefBarterable => new TextObject("{=str_coop_barter_term_fief}fief"),
            TransferPrisonerBarterable or SetPrisonerFreeBarterable => new TextObject("{=str_coop_barter_term_prisoner}prisoner"),
            _ => new TextObject("{=str_coop_barter_term_generic}term"),
        };

        bool isZero = barterable != null && barterable.CurrentAmount <= 0;
        if (isZero)
            return TermSetToZeroText.SetTextVariable("TERM", term);
        return TermCannotBeSentText.SetTextVariable("TERM", term);
    }

    /// <summary>
    /// Describes one barterable as a wire term. Anything whose referenced object cannot be
    /// identified is refused rather than sent as a partial term.
    /// </summary>
    private static bool TryCreateTerm(
        Barterable barterable, string ownerId, IObjectManager manager, out PeaceBarterTerm term)
    {
        term = default;
        switch (barterable)
        {
            case GoldBarterable:
                term = new PeaceBarterTerm(PeaceBarterTermType.Gold, ownerId, null, null, true, barterable.CurrentAmount);
                return true;
            case ItemBarterable item:
                return TryCreateItemTerm(item, ownerId, manager, out term);
            case FiefBarterable fief when manager.TryGetId(fief.TargetSettlement, out var settlementId):
                term = new PeaceBarterTerm(PeaceBarterTermType.Fief, ownerId, settlementId, null, true, barterable.CurrentAmount);
                return true;
            case TransferPrisonerBarterable transfer when transfer._prisonerCharacter?.CharacterObject != null && manager.TryGetId(transfer._prisonerCharacter.CharacterObject, out var transferPrisonerId):
                term = new PeaceBarterTerm(PeaceBarterTermType.TransferPrisoner, ownerId, transferPrisonerId, null, true, barterable.CurrentAmount);
                return true;
            case SetPrisonerFreeBarterable release when release._prisonerCharacter?.CharacterObject != null && manager.TryGetId(release._prisonerCharacter.CharacterObject, out var releasePrisonerId):
                term = new PeaceBarterTerm(PeaceBarterTermType.ReleasePrisoner, ownerId, releasePrisonerId, null, true, barterable.CurrentAmount);
                return true;
            default:
                return false;
        }
    }

    private static bool TryCreateItemTerm(
        ItemBarterable item, string ownerId, IObjectManager manager, out PeaceBarterTerm term)
    {
        term = default;

        var equipment = item.ItemRosterElement.EquipmentElement;
        if (equipment.Item == null || !manager.TryGetId(equipment.Item, out var itemId)) return false;

        string modifierId = null;
        if (equipment.ItemModifier != null && !manager.TryGetId(equipment.ItemModifier, out modifierId)) return false;

        term = new PeaceBarterTerm(
            PeaceBarterTermType.Item, ownerId, itemId, modifierId, equipment.ItemModifier == null, item.CurrentAmount);
        return true;
    }
}
