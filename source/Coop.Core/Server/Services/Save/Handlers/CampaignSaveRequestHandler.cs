using Common;
using Common.Logging;
using Common.Messaging;
using Common.Network;
using Coop.Core.Server.Services.Save.Messages;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.Heroes.Interfaces;
using GameInterface.Services.Save.Messages;
using LiteNetLib;
using Serilog;
using System;

namespace Coop.Core.Server.Services.Save.Handlers;

/// <summary>Queues a campaign save and replies to the requester once both save files have a result.</summary>
internal class CampaignSaveRequestHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<CampaignSaveRequestHandler>();
    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly ISaveInterface saves;

    private NetPeer requester;
    private string saveName;
    private bool sessionWritten;
    private DateTime nextRequestAt;

    public CampaignSaveRequestHandler(IMessageBroker messageBroker, INetwork network, ISaveInterface saves)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.saves = saves;

        messageBroker.Subscribe<NetworkRequestCampaignSave>(Handle_NetworkRequestCampaignSave);
        messageBroker.Subscribe<CoopSessionWritten>(Handle_CoopSessionWritten);
        messageBroker.Subscribe<GameSaveCompleted>(Handle_GameSaveCompleted);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<NetworkRequestCampaignSave>(Handle_NetworkRequestCampaignSave);
        messageBroker.Unsubscribe<CoopSessionWritten>(Handle_CoopSessionWritten);
        messageBroker.Unsubscribe<GameSaveCompleted>(Handle_GameSaveCompleted);
    }

    private void Handle_NetworkRequestCampaignSave(MessagePayload<NetworkRequestCampaignSave> payload)
    {
        if (payload.Who is not NetPeer peer) return;

        // A request received during the write can reach the game thread after the save finishes.
        GameThread.RunSafe(() =>
        {
            if (requester != null || payload.When < nextRequestAt || saves.IsSaving)
            {
                network.Send(peer, new SendInformationMessage("The server is already saving or just finished a save."));
                return;
            }

            try
            {
                saveName = saves.CampaignSaveName;
                if (saveName != null && saves.TryQueueSave(saveName))
                {
                    requester = peer;
                    sessionWritten = false;
                    return;
                }
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Failed to queue a requested campaign save");
            }

            network.Send(peer, new SendInformationMessage("The server could not start a campaign save."));
        });
    }

    private void Handle_CoopSessionWritten(MessagePayload<CoopSessionWritten> payload)
    {
        if (requester != null && payload.What.SaveName == saveName)
            sessionWritten = payload.What.Success;
    }

    private void Handle_GameSaveCompleted(MessagePayload<GameSaveCompleted> payload)
    {
        nextRequestAt = payload.When.AddSeconds(1);
        if (requester == null) return;

        // The save limit can reject a save before it gets a name.
        var result = payload.What;
        bool refusedWithoutName = !result.Success && string.IsNullOrEmpty(result.SaveName);
        if (!refusedWithoutName && result.SaveName != saveName) return;

        var peer = requester;
        requester = null;
        network.Send(peer, new SendInformationMessage(result.Success && sessionWritten
            ? $"Campaign saved on the server as {saveName}."
            : "The server failed to save the campaign."));
    }
}
