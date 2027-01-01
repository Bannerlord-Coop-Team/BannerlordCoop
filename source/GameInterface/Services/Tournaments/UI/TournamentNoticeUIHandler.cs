using Common;
using Coop.Api.Messaging;
using Common.Network;
using GameInterface.Services.Tournaments.Messages;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace GameInterface.Services.Tournaments.UI;

/// <summary>Displays notices from the authoritative tournament server.</summary>
internal sealed class TournamentNoticeUIHandler : IHandler
{
    private readonly IMessageBroker messageBroker;
    private readonly IRelayNetwork[] relayNetworks;

    public TournamentNoticeUIHandler(
        IMessageBroker messageBroker,
        IEnumerable<IRelayNetwork> relayNetworks = null)
    {
        this.messageBroker = messageBroker;
        this.relayNetworks = relayNetworks?.ToArray() ?? Array.Empty<IRelayNetwork>();

        messageBroker.Subscribe<NetworkTournamentRequestRejected>(Handle_Rejected);
        messageBroker.Subscribe<NetworkTournamentDisconnectLoss>(Handle_DisconnectLoss);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<NetworkTournamentRequestRejected>(Handle_Rejected);
        messageBroker.Unsubscribe<NetworkTournamentDisconnectLoss>(Handle_DisconnectLoss);
    }

    private void Handle_Rejected(MessagePayload<NetworkTournamentRequestRejected> payload)
        => ShowNotice(payload.Who, () => payload.What.Reason);

    private void Handle_DisconnectLoss(MessagePayload<NetworkTournamentDisconnectLoss> payload)
        => ShowNotice(payload.Who, () => new TextObject(
            "{=coop_tournament_disconnect_loss}You lost your tournament match while you were away.").ToString());

    // Build localized text on the game thread.
    private void ShowNotice(object sender, Func<string> getMessage)
    {
        if (ModInformation.IsServer ||
            !TournamentServerMessageGuard.IsTrusted(sender, relayNetworks))
            return;

        GameThread.RunSafe(() =>
        {
            string message = getMessage();
            if (!string.IsNullOrEmpty(message))
                InformationManager.DisplayMessage(new InformationMessage(message));
        }, context: nameof(TournamentNoticeUIHandler));
    }
}
