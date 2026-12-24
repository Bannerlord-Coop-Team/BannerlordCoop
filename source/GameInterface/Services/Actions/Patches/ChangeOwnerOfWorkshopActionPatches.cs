using Common;
using Common.Messaging;
using Common.Util;
using GameInterface.Services.Actions.Messages;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.Workshops;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.CampaignSystem.Settlements.Workshops;
using TaleWorlds.Library;
using TaleWorlds.Core;

namespace GameInterface.Services.Actions.Patches;

[HarmonyPatch(typeof(ChangeOwnerOfWorkshopAction))]
internal class ChangeOwnerOfWorkshopActionPatches
{
    [HarmonyPatch(nameof(ChangeOwnerOfWorkshopAction.ApplyByPlayerBuying))]
    [HarmonyPrefix]
    private static bool ApplyByPlayerBuyingPrefix(Workshop workshop)
    {
        if (ModInformation.IsServer) return true;
        if (!ContainerProvider.TryResolve<IWorkshopManagement>(out var management) ||
            !management.CanBuy(Hero.MainHero)) return false;

        var buyer = Hero.MainHero;
        var purchase = new WorkshopOwnerChanged(workshop, workshop.Owner, buyer, workshop.WorkshopType, 0,
            Campaign.Current.Models.WorkshopModel.GetCostForPlayer(workshop), isPurchase: true);
        MessageBroker.Instance.Publish(null, purchase);
        return false;
    }

    [HarmonyPatch(nameof(ChangeOwnerOfWorkshopAction.ApplyInternal))]
    [HarmonyPrefix]
    public static bool ApplyInternalPrefix(Workshop workshop, Hero newOwner, WorkshopType workshopType, int capital, int cost)
    {
        // Send message to server to manage workshop with new owner if called on client
        if (ModInformation.IsClient)
        {
            if (workshop.Owner != newOwner)
            {
                Hero expectedOwner = workshop.Owner;
                ApplyPredictedWorkshopOwnership(workshop, newOwner);

                var message = new WorkshopOwnerChanged(workshop, expectedOwner, newOwner, workshopType, capital, cost);
                MessageBroker.Instance.Publish(null, message);
            }

            ApplyPredictedWorkshopData(workshop, newOwner);
            return false;
        }

        // Replace implementation on server
        ApplyInternalOverride(workshop, newOwner, workshopType, capital, cost);

        return false;
    }

    internal static void ApplyPredictedWorkshopOwnership(Workshop workshop, Hero newOwner)
    {
        if (workshop == null || newOwner == null || workshop.Owner == newOwner) return;

        using (new AllowedThread())
        {
            Hero owner = workshop.Owner;
            if (owner != null)
            {
                owner._ownedWorkshops?.Remove(workshop);
            }

            if (newOwner._ownedWorkshops == null)
            {
                newOwner._ownedWorkshops = new MBList<Workshop>();
            }

            workshop._owner = newOwner;
            if (!newOwner._ownedWorkshops.Contains(workshop))
            {
                newOwner._ownedWorkshops.Add(workshop);
            }
        }
    }

    internal static void ApplyPredictedWorkshopData(Workshop workshop, Hero newOwner)
    {
        if (workshop == null || newOwner == null || newOwner != Hero.MainHero || workshop.Settlement == null) return;

        var workshopsBehavior = Campaign.Current?.GetCampaignBehavior<WorkshopsCampaignBehavior>();
        if (workshopsBehavior == null) return;

        using (new AllowedThread())
        {
            workshopsBehavior.EnsureBehaviorDataSize();
            if (workshopsBehavior.GetDataOfWorkshop(workshop) == null)
            {
                workshopsBehavior.AddNewWorkshopData(workshop);
            }
            workshopsBehavior.AddNewWarehouseDataIfNeeded(workshop.Settlement);
        }
    }

    public static void ApplyInternalOverride(Workshop workshop, Hero newOwner, WorkshopType workshopType, int capital, int cost)
    {
        GameThread.RunSafe(() =>
        {
            Hero owner = workshop.Owner;
            workshop.ChangeOwnerOfWorkshop(newOwner, workshopType, capital);
            if (newOwner.IsPlayerHero() && cost > 0)
            {
                GiveGoldAction.ApplyBetweenCharacters(newOwner, owner, cost, false);
            }
            if (owner.IsPlayerHero() && cost > 0)
            {
                GiveGoldAction.ApplyBetweenCharacters(null, owner, cost, false);
            }
            CampaignEventDispatcher.Instance.OnWorkshopOwnerChanged(workshop, owner);
        });
    }
}

[HarmonyPatch(typeof(ConversationManager), nameof(ConversationManager.DoOption), typeof(int))]
internal static class WorkshopPurchaseConversationPatch
{
    private const string BuyOption = "workshop_notable_player_buy_positive";
    private const string CancelOption = "workshop_notable_player_buy_negative";

    [HarmonyPrefix]
    private static bool Prefix(ConversationManager __instance, int optionIndex)
    {
        if (ModInformation.IsServer) return true;

        var options = __instance.CurOptions;
        var option = options[optionIndex];
        if (option.Id != BuyOption) return true;

        var buyer = Hero.MainHero;
        var workshop = Campaign.Current.GetCampaignBehavior<WorkshopsCharactersCampaignBehavior>()._lastSelectedWorkshop;
        var seller = Hero.OneToOneConversationHero;
        if (workshop == null || workshop.Owner != seller ||
            !ContainerProvider.TryResolve<IWorkshopManagement>(out var management) || !management.CanBuy(buyer))
        {
            __instance.DoOption(CancelOption);
            return false;
        }

        int cost = Campaign.Current.Models.WorkshopModel.GetCostForPlayer(workshop);
        bool IsCurrent() => __instance.IsConversationInProgress &&
            ReferenceEquals(__instance.CurOptions, options) && options.Contains(option);
        void Complete(bool purchased)
        {
            if (!IsCurrent()) return;

            if (!purchased)
            {
                __instance.DoOption(CancelOption);
                return;
            }

            // The server already ran the purchase consequence; play only the NPC's reply.
            __instance.ActiveToken = __instance._sentences[option.SentenceNo].OutputToken;
            __instance.DoOptionContinue();
        }

        void Confirm()
        {
            if (!IsCurrent()) return;
            if (workshop.Owner != seller)
            {
                Complete(false);
                return;
            }

            MessageBroker.Instance.Publish(null, new WorkshopPurchaseConfirmed(workshop, cost, Complete));
        }

        if (buyer == buyer.Clan.Leader)
            Confirm();
        else
            InformationManager.ShowInquiry(new InquiryData(
                workshop.WorkshopType.Name.ToString(),
                GameTexts.FindText("str_coop_workshop_steward_purchase_confirm").SetTextVariable("GOLD", cost).ToString(),
                true, true, GameTexts.FindText("str_yes").ToString(), GameTexts.FindText("str_no").ToString(),
                Confirm, () => Complete(false)));

        return false;
    }
}
