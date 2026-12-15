using Common.Network;
using GameInterface.Services.BloodFeuds.Data;
using GameInterface.Services.BloodFeuds.Messages;
using GameInterface.Services.ObjectManager;
using Helpers;
using SandBox.GauntletUI.Map;
using SandBox.View.Map;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.CampaignSystem.MapNotificationTypes;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Localization;
using static TaleWorlds.CampaignSystem.Actions.ChangeBloodFeudStateAction;

namespace GameInterface.Services.BloodFeuds.Interfaces;

/// <summary>
/// Client side of the blood feuds: mirrors this player's clan feuds into vanilla's clan fields, shows the vanilla
/// <see cref="TaleWorlds.CampaignSystem.CampaignBehaviors.ExecutionCampaignBehavior"/> notices and asks the server to settle a feud.
/// </summary>
public interface IBloodFeudClientInterface : IGameAbstraction
{
    void ApplyBloodFeuds(Dictionary<string, BloodFeudData> feuds, Dictionary<string, PendingSettlementExecution> pendingExecutions);
    void OnBloodFeudStateChanged(Clan clanWithFeud, BloodFeudChangeDetail detail, int penalizedClanCount);
    void ShowClanMemberExecutedNotice(Hero executedHero, Hero executor);
    void ShowLordExecutedNotice(Hero executedLord, Hero clanMember);
    void ShowClanMemberCapturedNotice(Hero clanMember, Clan feudedClan);
    void ShowSettlementExecutionNotice(Hero clanMember, Clan clanWithFeud, Settlement settlement, CampaignTime executionDate);
    void ShowSettlementExecutionCancelledNotice(Hero clanMember, Clan feudedClan);
    void RequestSettleBloodFeudByRansomPayment(Clan clan, int bloodMoney);
}

internal class BloodFeudClientInterface : IBloodFeudClientInterface
{
    private readonly IObjectManager objectManager;
    private readonly INetwork network;

    public BloodFeudClientInterface(IObjectManager objectManager, INetwork network)
    {
        this.objectManager = objectManager;
        this.network = network;
    }

    public void ApplyBloodFeuds(Dictionary<string, BloodFeudData> feuds, Dictionary<string, PendingSettlementExecution> pendingExecutions)
    {
        foreach (Clan clan in Clan.All)
        {
            BloodFeudData feud = null;
            if (feuds != null && objectManager.TryGetId(clan, out var clanId))
                feuds.TryGetValue(clanId, out feud);

            clan.HasBloodFeudWithPlayer = feud?.HasBloodFeud ?? false;
            clan.BloodFeudExecutionsDoneCount = feud?.ExecutionsDoneCount ?? 0;
            clan.BloodFeudExecutionsReceivedCount = feud?.ExecutionsReceivedCount ?? 0;
        }

        if (pendingExecutions == null) return;

        // The notice only lives on the client, so a player joining or entering the clan needs its pending executions shown
        foreach (var pendingExecution in pendingExecutions)
        {
            if (!objectManager.TryGetObjectWithLogging<Hero>(pendingExecution.Key, out var clanMember)) continue;
            if (!objectManager.TryGetObjectWithLogging<Clan>(pendingExecution.Value.CapturerClanId, out var clanWithFeud)) continue;

            Settlement settlement = clanMember.PartyBelongedToAsPrisoner?.Settlement;
            if (settlement == null) continue;

            ShowSettlementExecutionNotice(clanMember, clanWithFeud, settlement, new CampaignTime(pendingExecution.Value.ExecutionDateTicks));
        }
    }

    public void OnBloodFeudStateChanged(Clan clanWithFeud, BloodFeudChangeDetail detail, int penalizedClanCount)
    {
        if (detail.IsStart())
        {
            ShowFeudStartedNotice(clanWithFeud, detail, penalizedClanCount);
        }
        else
        {
            ShowFeudEndedNotice(clanWithFeud, detail);
        }

        // Refreshes the feud icons, the server already applied the feud and no listener reads the executed hero
        CampaignEventDispatcher.Instance.OnBloodFeudStateChanged(clanWithFeud, null, ToVanillaDetail(detail));
    }

    public void ShowClanMemberExecutedNotice(Hero executedHero, Hero executor)
    {
        TextObject textObject = new TextObject("{=xwMNKupG}The {EXECUTOR_CLAN} pursues their feud against you by executing your {RELATION} {CLAN_MEMBER.NAME}.");
        StringHelpers.SetCharacterProperties("CLAN_MEMBER", executedHero.CharacterObject, textObject);
        textObject.SetTextVariable("EXECUTOR_CLAN", executor.Clan.Name);
        textObject.SetTextVariable("RELATION", ConversationHelper.GetHeroRelationToHeroTextShort(executedHero, Hero.MainHero, uppercaseFirst: false));
        Campaign.Current.CampaignInformationManager.NewMapNoticeAdded(new BloodFeudClanMemberGotExecutedMapNotification(executedHero, executor, CampaignTime.Now, textObject));
    }

    public void ShowLordExecutedNotice(Hero executedLord, Hero clanMember)
    {
        Campaign.Current.GetCampaignBehavior<ExecutionCampaignBehavior>()?.OnPlayerMemberExecutedAHero(executedLord, clanMember);
    }

    public void ShowClanMemberCapturedNotice(Hero clanMember, Clan feudedClan)
    {
        Campaign.Current.GetCampaignBehavior<ExecutionCampaignBehavior>()?.ShowClanMemberCapturedByFeudedClanNotification(clanMember, feudedClan);
    }

    public void ShowSettlementExecutionNotice(Hero clanMember, Clan clanWithFeud, Settlement settlement, CampaignTime executionDate)
    {
        TextObject textObject = new TextObject("{=8IP5qoyq}{CLAN_MEMBER.NAME}, your {RELATION}, is held prisoner by the {OTHER_CLAN} in {SETTLEMENT}. As your two clans have a blood feud, they plan to execute {?CLAN_MEMBER.GENDER}her{?}him{\\?} in {DAYS} {?DAYS > 1}days{?}day{\\?}.");
        StringHelpers.SetCharacterProperties("CLAN_MEMBER", clanMember.CharacterObject, textObject);
        textObject.SetTextVariable("SETTLEMENT", settlement.Name);
        textObject.SetTextVariable("DAYS", executionDate.RemainingDaysFromNow);
        textObject.SetTextVariable("OTHER_CLAN", clanWithFeud.Name);
        textObject.SetTextVariable("RELATION", ConversationHelper.GetHeroRelationToHeroTextShort(clanMember, Hero.MainHero, uppercaseFirst: false));
        Campaign.Current.CampaignInformationManager.NewMapNoticeAdded(new BloodFeudClanMemberCapturedMapNotification(clanMember, executionDate, settlement, textObject));
    }

    public void ShowSettlementExecutionCancelledNotice(Hero clanMember, Clan feudedClan)
    {
        // Vanilla leaves the pending notice counting down when the execution is cancelled while the hero stays imprisoned
        var notificationItems = MapScreen.Instance?.GetMapView<GauntletMapNotificationView>()?._dataSource?.NotificationItems;
        var pendingNotice = notificationItems?.FirstOrDefault(item => item.Data is BloodFeudClanMemberCapturedMapNotification notice && notice.CaptiveHero == clanMember && notice.Settlement != null);
        pendingNotice?.ExecuteRemove();

        // Null when the feuded clan was destroyed, which leaves no clan to name
        if (feudedClan == null) return;

        TextObject textObject = new TextObject("{=str_coop_blood_feud_execution_risk_ended}Your {RELATION} {CLAN_MEMBER.NAME} is no longer at risk of being executed " +
            "as part of your blood feud with {FEUDED_CLAN}.");
        StringHelpers.SetCharacterProperties("CLAN_MEMBER", clanMember.CharacterObject, textObject);
        textObject.SetTextVariable("FEUDED_CLAN", feudedClan.Name);
        textObject.SetTextVariable("RELATION", ConversationHelper.GetHeroRelationToHeroTextShort(clanMember, Hero.MainHero, uppercaseFirst: false));
        Campaign.Current.CampaignInformationManager.NewMapNoticeAdded(new BloodFeudClanMemberExecuteCancelledMapNotification(clanMember, textObject));
    }

    public void RequestSettleBloodFeudByRansomPayment(Clan clan, int bloodMoney)
    {
        if (!objectManager.TryGetIdWithLogging(clan, out var clanId)) return;

        network.SendAll(new NetworkSettleBloodFeudByRansomPayment(clanId, bloodMoney));
    }

    private static void ShowFeudStartedNotice(Clan clanWithFeud, BloodFeudChangeDetail detail, int penalizedClanCount)
    {
        TextObject textObject;
        if (detail == BloodFeudChangeDetail.StartedByPlayerExecuteAHero)
        {
            textObject = new TextObject("{=3RvhG1HN}You have started a blood feud with the {CLAN}.");
        }
        else
        {
            textObject = new TextObject("{=99k8PGvq}The {CLAN} have started a blood feud with your clan, the {PLAYER_CLAN}.");
            textObject.SetTextVariable("PLAYER_CLAN", Clan.PlayerClan.Name);
        }
        textObject.SetTextVariable("CLAN", clanWithFeud.Name);
        Campaign.Current.CampaignInformationManager.NewMapNoticeAdded(new BloodFeudStartedMapNotification(textObject));

        if (penalizedClanCount > 0)
        {
            TextObject relationText = new TextObject("{=oqO9kjeW}The execution has hurt your relations with {COUNT} {?IS_PLURAL}clans{?}clan{\\?}.");
            MBTextManager.SetTextVariable("IS_PLURAL", (penalizedClanCount > 1) ? 1 : 0);
            relationText.SetTextVariable("COUNT", penalizedClanCount);
            MBInformationManager.AddQuickInformation(relationText);
        }
    }

    private static void ShowFeudEndedNotice(Clan clanWithFeud, BloodFeudChangeDetail detail)
    {
        TextObject textObject = detail switch
        {
            BloodFeudChangeDetail.SettledByAgreement => GameTexts.FindText("str_coop_blood_feud_ended_by_agreement"),
            BloodFeudChangeDetail.SettledByRansomPayment => new TextObject("{=fsfeamMz}Your blood feud with the {CLAN} has ended, as you paid them money to settle it."),
            BloodFeudChangeDetail.SettledByRelationIncrease => new TextObject("{=iNPcIqUj}Your blood feud with the {CLAN} has ended after relations between your clans improved."),
            _ => new TextObject("{=Px3DDMvV}You have decided not to pursue your blood feud with the {CLAN}, and it has ended."),
        };
        textObject.SetTextVariable("CLAN", clanWithFeud.Name);
        Campaign.Current.CampaignInformationManager.NewMapNoticeAdded(new BloodFeudEndedMapNotification(textObject));
    }

    // Vanilla has no agreement detail, and an agreement clears the execution counts like a ransom payment
    private static ChangeBloodFeudActionDetail ToVanillaDetail(BloodFeudChangeDetail detail)
    {
        return detail switch
        {
            BloodFeudChangeDetail.SettledByRelationIncrease => ChangeBloodFeudActionDetail.SettledByRelationIncrease,
            BloodFeudChangeDetail.StartedByPlayerExecuteAHero => ChangeBloodFeudActionDetail.StartedByPlayerExecuteAHero,
            BloodFeudChangeDetail.StartedByAIExecutePlayerRelative => ChangeBloodFeudActionDetail.StartedByAIExecutePlayerRelative,
            BloodFeudChangeDetail.SettledByRansomPayment or BloodFeudChangeDetail.SettledByAgreement => ChangeBloodFeudActionDetail.SettledByRansomPayment,
            _ => throw new ArgumentOutOfRangeException(nameof(detail), detail, null),
        };
    }
}
