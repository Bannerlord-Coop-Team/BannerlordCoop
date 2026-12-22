using Common;
using Coop.Api.Messaging;
using Common.Network;
using GameInterface.Configuration;
using GameInterface.CoopSessionData;
using GameInterface.Services.Clans.Messages;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.MapEvents.Patches;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.UI.Notifications.Messages;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace GameInterface.Services.Clans;

public interface IClanFinance : IGameAbstraction
{
    bool IsNonLeaderMember(Hero hero);
    bool CanChangeGold(Hero hero);
    ExplainedNumber CalculateStoppedGoldChange(Hero hero, bool includeDescriptions);
    void UpdateDisconnectedHeroes(string[] heroIds);
    ClanFinanceSettings GetSettings(Hero member);
    void Initialize(Dictionary<string, ClanFinanceSettings> settings);
    bool TryChange(Hero actor, Hero member, Clan clan, int amount, bool tribute);
    void Apply(string memberId, ClanFinanceSettings settings);
    void Clear(Hero hero);
    void AddPaymentExpenses(Clan clan, ref ExplainedNumber change);
    ExplainedNumber CalculateMemberGoldChange(Hero member, bool includeDescriptions = true, bool applyWithdrawals = false);
    int ApplyDailyTransfers(Clan clan);
}

public class ClanFinance : IClanFinance
{
    private readonly IPlayerManager playerManager;
    private readonly IObjectManager objectManager;
    private readonly IMessageBroker messageBroker;
    private readonly ICoopSessionProvider coopSessionProvider;
    private readonly INetwork network;
    private HashSet<string> disconnectedHeroes = new();

    private Dictionary<string, ClanFinanceSettings> Settings => coopSessionProvider.CoopSession.ClanFinance;

    public ClanFinance(
        IPlayerManager playerManager,
        IObjectManager objectManager,
        IMessageBroker messageBroker,
        ICoopSessionProvider coopSessionProvider,
        INetwork network)
    {
        this.playerManager = playerManager;
        this.objectManager = objectManager;
        this.messageBroker = messageBroker;
        this.coopSessionProvider = coopSessionProvider;
        this.network = network;
    }

    public bool IsNonLeaderMember(Hero hero) => hero?.Clan?.Leader != null && hero.Clan.Leader != hero && playerManager.Contains(hero);

    public void Initialize(Dictionary<string, ClanFinanceSettings> settings)
    {
        disconnectedHeroes.Clear();
        Settings.Clear();
        if (settings == null) return;

        foreach (var pair in settings)
        {
            Settings[pair.Key] = pair.Value;
        }
    }

    public void UpdateDisconnectedHeroes(string[] heroIds) =>
        disconnectedHeroes = new HashSet<string>(heroIds ?? Array.Empty<string>());

    public bool CanChangeGold(Hero hero)
    {
        if (hero == null) return false;

        // Calculate gold change for AI heroes normally
        if (!hero.IsPlayerHero()) return true;

        // Don't tick gold change for disconnected players based on config
        if (!ModConfigProvider.ModOptions.GoldFoodInfluenceChangeForDisconnectedPlayers)
        {
            bool disconnected = ModInformation.IsServer
                ? playerManager.IsOwnerOfHeroDisconnected(hero)
                : objectManager.TryGetIdWithLogging(hero, out var heroId) && disconnectedHeroes.Contains(heroId);
            if (disconnected) return false;
        }

        if (IsGoldChangeDisabledInSettlement(hero)) return false;

        var mapEvent = hero.PartyBelongedTo?.MapEvent;

        // Hero not in a map event, calculate gold change normally
        if (mapEvent == null) return true;

        // Gold change is disabled in battles, skip this tick
        if (ModConfigProvider.ModOptions.GoldFoodInfluenceChangeInBattles == GoldFoodChangeMode.Disabled) return false;

        // Use gold food consumption window to determine if the gold change should be calculated based on config.
        // This way players only have a gold change at most once during a map event when set to OneDayMax.
        if (ModConfigProvider.ModOptions.GoldFoodInfluenceChangeInBattles == GoldFoodChangeMode.OneDayMax
            && !InteractionPatches.IsWithinGoldFoodConsumptionWindow(mapEvent)) return false;

        return true;
    }

    // True when the host config stops a player hero's gold change inside a settlement.
    private bool IsGoldChangeDisabledInSettlement(Hero hero) =>
        hero != null && hero.IsPlayerHero() && hero.CurrentSettlement != null
        && !ModConfigProvider.ModOptions.GoldFoodInfluenceChangeInSettlements;

    public ExplainedNumber CalculateStoppedGoldChange(Hero hero, bool includeDescriptions)
    {
        var change = new ExplainedNumber(0f, includeDescriptions);
        if (includeDescriptions && IsGoldChangeDisabledInSettlement(hero))
        {
            // ExplainedNumber.Add drops zero values, so write the reason line straight to the explainer.
            change._explainer.AddLine(GameTexts.FindText("str_coop_gold_change_disabled_in_settlements").ToString(), 0f,
                ExplainedNumber.StatExplainer.OperationType.Add);
        }

        return change;
    }

    public ClanFinanceSettings GetSettings(Hero member)
    {
        if (!IsNonLeaderMember(member)) return null;
        if (!objectManager.TryGetIdWithLogging(member, out var memberId)) return null;
        if (!Settings.TryGetValue(memberId, out var settings)) return null;

        return settings.ClanId == member.Clan.StringId && settings.LeaderId == member.Clan.Leader.StringId
            ? settings : null;
    }

    public bool TryChange(Hero actor, Hero member, Clan clan, int amount, bool isTribute)
    {
        // Guard against invalid changes
        if (amount < 0 || !IsNonLeaderMember(member) || member.Clan != clan || actor?.Clan != clan ||
            (isTribute ? actor != member : actor != clan.Leader)) return false;

        // Non-leader members can send one time tribute payments to the clan leader
        if (isTribute)
        {
            amount = Transfer(member, clan.Leader, amount, disableNotification: false);

            if (!PlayerManager.TryGetControlledObjectInfo(clan.Leader, out var controller)) return false;
            if (!playerManager.TryGetPeer(controller.ObjectControllerId, out var peer)) return false;

            if (amount > 0)
            {
                var message = new SendInformationMessage(GameTexts.FindText("str_coop_clan_tribute_received")
                    .SetTextVariable("HERO", member.Name).SetTextVariable("AMOUNT", amount).ToString());

                network.Send(peer, message);
            }

            return true;
        }

        if (!objectManager.TryGetIdWithLogging(member, out var memberId)) return false;

        // Clan leader changed a payment for a player, update these finance settings
        var settings = new ClanFinanceSettings(clan.StringId, clan.Leader.StringId, amount);
        Apply(memberId, settings);

        messageBroker.Publish(this, new ClanFinanceChanged(memberId, settings));
        messageBroker.Publish(this, new ClanManagementChanged(clan, ClanManagementRefresh.Finances));

        return true;
    }

    public void Apply(string memberId, ClanFinanceSettings settings)
    {
        if (settings == null) Settings.Remove(memberId);
        else Settings[memberId] = settings;
    }

    public void Clear(Hero hero)
    {
        if (!objectManager.TryGetIdWithLogging(hero, out var memberId)) return;
        if (!Settings.Remove(memberId)) return;

        messageBroker.Publish(this, new ClanFinanceChanged(memberId, null));
    }

    private IEnumerable<Hero> GetNonLeaderMembers(Clan clan) => clan.Heroes.Where(hero =>
        hero.IsAlive && hero.Clan == clan && IsNonLeaderMember(hero));

    public void AddPaymentExpenses(Clan clan, ref ExplainedNumber change)
    {
        // Don't add expenses if clan leader is occupied
        if (!CanChangeGold(clan.Leader)) return;

        foreach (var (member, amount) in GetPredictedPayments(clan))
        {
            if (amount != 0)
            {
                change.Add(-amount, GameTexts.FindText("str_coop_clan_payment_to").SetTextVariable("HERO", member.Name));
            }
        }
    }

    public ExplainedNumber CalculateMemberGoldChange(Hero member, bool includeDescriptions = true, bool applyWithdrawals = false)
    {
        // Don't calculate gold change if member is a clan leader or if occupied
        var change = new ExplainedNumber(0, includeDescriptions);
        if (!IsNonLeaderMember(member)) return change;
        if (!CanChangeGold(member)) return CalculateStoppedGoldChange(member, includeDescriptions);

        // Only add payment from clan leader if clan leader's gold change is available
        if (CanChangeGold(member.Clan.Leader))
        {
            int payment = applyWithdrawals
                ? Transfer(member.Clan.Leader, member, GetSettings(member)?.DailyPayment ?? 0)
                : GetPredictedPayments(member.Clan).FirstOrDefault(entry => entry.Member == member).Amount;

            change.Add(payment, GameTexts.FindText("str_coop_clan_payment_from_leader"));
        }

        // Add regular main party wage
        var party = member.PartyBelongedTo;
        if (party?.LeaderHero == member)
        {
            var financeModel = Campaign.Current.Models.ClanFinanceModel;
            var defaultModel = financeModel as DefaultClanFinanceModel ?? (DefaultClanFinanceModel)financeModel.BaseModel;
            int wage = defaultModel.CalculatePartyWage(party, Math.Max(0, member.Gold), applyWithdrawals);
            if (applyWithdrawals)
            {
                GiveGoldAction.ApplyBetweenCharacters(null, member, -wage, true);
            }

            change.Add(-wage, DefaultClanFinanceModel._mainPartywageText);
        }

        return change;
    }

    public int ApplyDailyTransfers(Clan clan)
    {
        int originalGold = clan.Leader.Gold;

        foreach (var member in GetNonLeaderMembers(clan))
        {
            int goldChange = MathF.Round(CalculateMemberGoldChange(member, includeDescriptions: false, applyWithdrawals: true).ResultNumber);
            if (goldChange != 0)
            {
                messageBroker.Publish(this, new NotifyDailyGoldChange(member, goldChange));
            }
        }

        return clan.Leader.Gold - originalGold;
    }

    private IEnumerable<(Hero Member, int Amount)> GetPredictedPayments(Clan clan)
    {
        int availableGold = clan.Leader.Gold;
        foreach (var member in GetNonLeaderMembers(clan))
        {
            if (!CanChangeGold(member)) continue;

            // Reserve earlier payments in the same order used by ApplyDailyTransfers.
            int amount = GetTransferAmount(availableGold, member, GetSettings(member)?.DailyPayment ?? 0);
            availableGold -= amount;
            yield return (member, amount);
        }
    }

    private int GetTransferAmount(int availableGold, Hero recipient, int amount) =>
        Math.Max(0, Math.Min(amount, Math.Min(availableGold, int.MaxValue - recipient.Gold)));

    private int Transfer(Hero payer, Hero recipient, int amount, bool disableNotification = true)
    {
        amount = GetTransferAmount(payer.Gold, recipient, amount);
        if (amount > 0)
        {
            GiveGoldAction.ApplyBetweenCharacters(payer, recipient, amount, disableNotification);
        }

        return amount;
    }
}
