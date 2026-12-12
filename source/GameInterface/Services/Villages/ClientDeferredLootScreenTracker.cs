using Common.Logging;
using Common.Messaging;
using GameInterface.Services.PlayerCaptivityService.Messages;
using GameInterface.Services.Villages.Data;
using GameInterface.Services.Villages.Interfaces;
using Serilog;
using System;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.Villages;

/// <summary>Defers a client's village loot screen until the current mission ends.</summary>
public interface IClientDeferredLootScreenTracker
{
    /// <summary>[Client, game thread] Open the authorized loot screen now or on the first tick after the mission.</summary>
    void OpenForceTransferLootScreen(ForceTransferPoolData pool);
}

/// <inheritdoc cref="IClientDeferredLootScreenTracker"/>
internal sealed class ClientDeferredLootScreenTracker : IClientDeferredLootScreenTracker, IDisposable
{
    private static readonly ILogger Logger = LogManager.GetLogger<ClientDeferredLootScreenTracker>();

    private readonly IMessageBroker messageBroker;
    private readonly IVillageHostileActionInterface villageHostileActionInterface;
    private readonly object deferredForceScreenGate = new object();
    private ForceTransferPoolData? deferredForceScreen;

    public ClientDeferredLootScreenTracker(IMessageBroker messageBroker, IVillageHostileActionInterface villageHostileActionInterface)
    {
        this.messageBroker = messageBroker;
        this.villageHostileActionInterface = villageHostileActionInterface;
        messageBroker.Subscribe<CampaignTick>(Handle_CampaignTick);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<CampaignTick>(Handle_CampaignTick);
        lock (deferredForceScreenGate)
        {
            deferredForceScreen = null;
        }
    }

    public void OpenForceTransferLootScreen(ForceTransferPoolData pool)
    {
        // Opening the screen during a battle interrupts the mission's exit flow.
        if (IsInMission())
        {
            ParkForceTransferScreen(pool);
            Logger.Information(
                "ForceTransfer loot screen deferred until mission end (Action={Action}, Settlement={SettlementId}, Request={RequestId})",
                pool.Action,
                pool.SettlementId,
                pool.RequestId);
            return;
        }

        villageHostileActionInterface.OpenForceTransferLootScreenNow(pool);
    }

    private void Handle_CampaignTick(MessagePayload<CampaignTick> payload)
    {
        if (IsInMission()) return;

        // The server validates the pool when the player clicks Done.
        if (!TryTakeParkedForceTransferScreen(out var pool))
            return;

        Logger.Information(
            "ForceTransfer deferred loot screen opened after mission (Action={Action}, Settlement={SettlementId}, Request={RequestId})",
            pool.Action,
            pool.SettlementId,
            pool.RequestId);
        villageHostileActionInterface.OpenForceTransferLootScreenNow(pool);
    }

    internal void ParkForceTransferScreen(ForceTransferPoolData pool)
    {
        lock (deferredForceScreenGate)
        {
            // Keep the most recent reward if two authorizations arrive before the next eligible tick.
            if (deferredForceScreen != null)
            {
                Logger.Warning(
                    "ForceTransfer deferred screen replaced (OldRequest={OldRequestId}, NewRequest={NewRequestId})",
                    deferredForceScreen.Value.RequestId,
                    pool.RequestId);
            }

            deferredForceScreen = pool;
        }
    }

    internal bool TryTakeParkedForceTransferScreen(out ForceTransferPoolData pool)
    {
        lock (deferredForceScreenGate)
        {
            pool = default;
            if (deferredForceScreen == null) return false;

            pool = deferredForceScreen.Value;
            deferredForceScreen = null;
            return true;
        }
    }

    private static bool IsInMission()
    {
        return MissionState.Current != null || Mission.Current != null;
    }
}
