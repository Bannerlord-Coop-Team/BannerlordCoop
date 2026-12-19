using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using Coop.Core.Server.Services.Save.Messages;
using GameInterface.Configuration;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.Heroes.Interfaces;
using GameInterface.Services.Save.Messages;
using LiteNetLib;
using Serilog;
using System;

namespace Coop.Core.Server.Services.Save.Handlers;

/// <summary>Replies to the requesting player after the server finishes saving both files.</summary>
internal class CampaignSaveRequestHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<CampaignSaveRequestHandler>();
    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly ICampaignSaveRunner runner;
    private readonly ISaveInterface saves;
    private readonly bool allowPlayerSaves;
    private readonly int cooldownSeconds;

    private CampaignSaveRequest pending;
    private DateTime nextRequestAt;

    public CampaignSaveRequestHandler(IMessageBroker messageBroker, INetwork network, ICampaignSaveRunner runner,
        IModConfig config, ISaveInterface saves)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.runner = runner;
        this.saves = saves;
        var options = config.Data.ModOptions;
        allowPlayerSaves = options?.AllowPlayerSaves ?? true;
        cooldownSeconds = Math.Max(1, options?.PlayerSaveCooldownSeconds ?? 300);

        messageBroker.Subscribe<NetworkRequestCampaignSave>(Handle_NetworkRequestCampaignSave);
        messageBroker.Subscribe<CoopSessionWritten>(Handle_CoopSessionWritten);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<NetworkRequestCampaignSave>(Handle_NetworkRequestCampaignSave);
        messageBroker.Unsubscribe<CoopSessionWritten>(Handle_CoopSessionWritten);
    }

    private void Handle_NetworkRequestCampaignSave(MessagePayload<NetworkRequestCampaignSave> payload)
    {
        if (payload.Who is not NetPeer peer) return;
        if (!allowPlayerSaves)
        {
            network.Send(peer, new SendInformationMessage("Player saves are disabled on this server."));
            return;
        }

        // A request received during the write can reach the game thread after the save finishes.
        GameThread.RunSafe(() =>
        {
            if (pending != null || runner.IsSaving)
            {
                network.Send(peer, new SendInformationMessage("The server is already saving."));
                return;
            }

            if (payload.When < nextRequestAt)
            {
                network.Send(peer, new SendInformationMessage(
                    $"Players can request one save every {cooldownSeconds} seconds across the server."));
                return;
            }

            try
            {
                string saveName = runner.SaveName;
                if (!string.IsNullOrEmpty(saveName))
                {
                    // The direct file save can publish CoopSessionWritten and complete inside TrySave.
                    pending = new CampaignSaveRequest(saveName, saves.GetWorldSaveMetaData(saveName), success =>
                        GameThread.RunSafe(() => FinishSave(peer, success)));
                    // A failed start can already have copied the world and its history.
                    nextRequestAt = DateTime.UtcNow.AddSeconds(cooldownSeconds);
                    if (runner.TrySave(pending)) return;
                }
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Failed to start a requested campaign save");
            }

            pending = null;
            network.Send(peer, new SendInformationMessage("The server could not start a campaign save."));
        });
    }

    private void Handle_CoopSessionWritten(MessagePayload<CoopSessionWritten> payload)
    {
        if (pending != null && payload.What.SaveName == pending.SaveName)
            pending.SessionWritten = payload.What.Success;
    }

    private void FinishSave(NetPeer peer, bool success)
    {
        var request = pending;
        pending = null;
        network.Send(peer, new SendInformationMessage(success && request.SessionWritten
            ? $"Campaign saved on the server as {request.SaveName}."
            : "The server failed to save the campaign."));
    }
}
