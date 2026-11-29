using Common;
using Common.Messaging;
using GameInterface.Services.BloodFeuds.Interfaces;
using GameInterface.Services.BloodFeuds.Messages;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;

namespace GameInterface.Services.BloodFeuds.Handlers;

/// <summary>
/// Hands the server's blood feud messages to <see cref="IBloodFeudClientInterface"/> on clients and ransom requests to <see cref="IExecutionCampaignBehaviorInterface"/> on the server
/// </summary>
internal class BloodFeudHandler : IHandler
{
    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly IPlayerManager playerManager;
    private readonly IExecutionCampaignBehaviorInterface executionInterface;
    private readonly IBloodFeudClientInterface clientInterface;

    public BloodFeudHandler(
        IMessageBroker messageBroker,
        IObjectManager objectManager,
        IPlayerManager playerManager,
        IExecutionCampaignBehaviorInterface executionInterface,
        IBloodFeudClientInterface clientInterface)
    {
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.playerManager = playerManager;
        this.executionInterface = executionInterface;
        this.clientInterface = clientInterface;

        messageBroker.Subscribe<NetworkUpdateBloodFeuds>(Handle_NetworkUpdateBloodFeuds);
        messageBroker.Subscribe<NetworkNotifyBloodFeudStateChanged>(Handle_NetworkNotifyBloodFeudStateChanged);
        messageBroker.Subscribe<NetworkNotifyBloodFeudClanMemberExecuted>(Handle_NetworkNotifyBloodFeudClanMemberExecuted);
        messageBroker.Subscribe<NetworkNotifyBloodFeudLordExecuted>(Handle_NetworkNotifyBloodFeudLordExecuted);
        messageBroker.Subscribe<NetworkNotifyBloodFeudClanMemberCaptured>(Handle_NetworkNotifyBloodFeudClanMemberCaptured);
        messageBroker.Subscribe<NetworkNotifyBloodFeudSettlementExecutionStarted>(Handle_NetworkNotifyBloodFeudSettlementExecutionStarted);
        messageBroker.Subscribe<NetworkNotifyBloodFeudSettlementExecutionCancelled>(Handle_NetworkNotifyBloodFeudSettlementExecutionCancelled);
        messageBroker.Subscribe<NetworkSettleBloodFeudByRansomPayment>(Handle_NetworkSettleBloodFeudByRansomPayment);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<NetworkUpdateBloodFeuds>(Handle_NetworkUpdateBloodFeuds);
        messageBroker.Unsubscribe<NetworkNotifyBloodFeudStateChanged>(Handle_NetworkNotifyBloodFeudStateChanged);
        messageBroker.Unsubscribe<NetworkNotifyBloodFeudClanMemberExecuted>(Handle_NetworkNotifyBloodFeudClanMemberExecuted);
        messageBroker.Unsubscribe<NetworkNotifyBloodFeudLordExecuted>(Handle_NetworkNotifyBloodFeudLordExecuted);
        messageBroker.Unsubscribe<NetworkNotifyBloodFeudClanMemberCaptured>(Handle_NetworkNotifyBloodFeudClanMemberCaptured);
        messageBroker.Unsubscribe<NetworkNotifyBloodFeudSettlementExecutionStarted>(Handle_NetworkNotifyBloodFeudSettlementExecutionStarted);
        messageBroker.Unsubscribe<NetworkNotifyBloodFeudSettlementExecutionCancelled>(Handle_NetworkNotifyBloodFeudSettlementExecutionCancelled);
        messageBroker.Unsubscribe<NetworkSettleBloodFeudByRansomPayment>(Handle_NetworkSettleBloodFeudByRansomPayment);
    }

    private void Handle_NetworkUpdateBloodFeuds(MessagePayload<NetworkUpdateBloodFeuds> payload)
    {
        var data = payload.What;

        GameThread.RunSafe(() =>
        {
            clientInterface.ApplyBloodFeuds(data.Feuds, data.PendingExecutions);
        });
    }

    private void Handle_NetworkNotifyBloodFeudStateChanged(MessagePayload<NetworkNotifyBloodFeudStateChanged> payload)
    {
        var data = payload.What;

        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObjectWithLogging<Clan>(data.ClanId, out var clanWithFeud)) return;

            clientInterface.OnBloodFeudStateChanged(clanWithFeud, data.HasBloodFeud, data.Detail, data.PenalizedClanCount, data.SettledByAgreement);
        });
    }

    private void Handle_NetworkNotifyBloodFeudClanMemberExecuted(MessagePayload<NetworkNotifyBloodFeudClanMemberExecuted> payload)
    {
        var data = payload.What;

        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObjectWithLogging<Hero>(data.ExecutedHeroId, out var executedHero)) return;
            if (!objectManager.TryGetObjectWithLogging<Hero>(data.ExecutorHeroId, out var executor)) return;

            clientInterface.ShowClanMemberExecutedNotice(executedHero, executor);
        });
    }

    private void Handle_NetworkNotifyBloodFeudLordExecuted(MessagePayload<NetworkNotifyBloodFeudLordExecuted> payload)
    {
        var data = payload.What;

        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObjectWithLogging<Hero>(data.ExecutedHeroId, out var heroToExecute)) return;
            if (!objectManager.TryGetObjectWithLogging<Hero>(data.ClanMemberId, out var clanMember)) return;

            clientInterface.ShowLordExecutedNotice(heroToExecute, clanMember);
        });
    }

    private void Handle_NetworkNotifyBloodFeudClanMemberCaptured(MessagePayload<NetworkNotifyBloodFeudClanMemberCaptured> payload)
    {
        var data = payload.What;

        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObjectWithLogging<Hero>(data.ClanMemberId, out var clanMember)) return;
            if (!objectManager.TryGetObjectWithLogging<Clan>(data.FeudedClanId, out var feudedClan)) return;

            clientInterface.ShowClanMemberCapturedNotice(clanMember, feudedClan);
        });
    }

    private void Handle_NetworkNotifyBloodFeudSettlementExecutionStarted(MessagePayload<NetworkNotifyBloodFeudSettlementExecutionStarted> payload)
    {
        var data = payload.What;

        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObjectWithLogging<Hero>(data.ClanMemberId, out var clanMember)) return;
            if (!objectManager.TryGetObjectWithLogging<Clan>(data.FeudedClanId, out var clanWithFeud)) return;
            if (!objectManager.TryGetObjectWithLogging<Settlement>(data.SettlementId, out var settlement)) return;

            clientInterface.ShowSettlementExecutionNotice(clanMember, clanWithFeud, settlement, new CampaignTime(data.ExecutionDateTicks));
        });
    }

    private void Handle_NetworkNotifyBloodFeudSettlementExecutionCancelled(MessagePayload<NetworkNotifyBloodFeudSettlementExecutionCancelled> payload)
    {
        var data = payload.What;

        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObjectWithLogging<Hero>(data.ClanMemberId, out var clanMember)) return;
            // A destroyed capturer clan is already gone from the registry, and its countdown notice still has to go
            objectManager.TryGetObject<Clan>(data.FeudedClanId, out var feudedClan);

            clientInterface.ShowSettlementExecutionCancelledNotice(clanMember, feudedClan);
        });
    }

    private void Handle_NetworkSettleBloodFeudByRansomPayment(MessagePayload<NetworkSettleBloodFeudByRansomPayment> payload)
    {
        var data = payload.What;

        GameThread.RunSafe(() =>
        {
            if (!playerManager.TryGetSenderHero(payload.Who, out var playerHero)) return;
            if (!objectManager.TryGetObjectWithLogging<Clan>(data.ClanId, out var clan)) return;

            executionInterface.SettleBloodFeudByRansomPayment(playerHero, clan, data.BloodMoney);
        });
    }
}
