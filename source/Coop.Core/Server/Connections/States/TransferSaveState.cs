using Coop.Core.Server.Services.Save;
using GameInterface.Services.Players.Data;

namespace Coop.Core.Server.Connections.States;

/// <summary>Advances the connection to loading only after the join save has been sent.</summary>
public class TransferSaveState : ConnectionStateBase
{
    private readonly bool saveSent;

    public TransferSaveState(IConnectionLogic connectionLogic, IJoinSaveTransfer transfer, Player acknowledgedPlayer)
        : base(connectionLogic)
    {
        saveSent = transfer.SendOrDisconnect(connectionLogic.Peer, acknowledgedPlayer);
    }

    public override bool IsLoading => true;

    public override void Dispose()
    {
    }

    public override void CreateCharacter()
    {
    }

    public override void EnterCampaign()
    {
    }

    public override void EnterMission()
    {
    }

    public override void Load()
    {
        // Callers invoke Load even when the transfer failed and the peer is disconnecting.
        if (saveSent) ConnectionLogic.SetState<LoadingState>();
    }

    public override void TransferSave(Player acknowledgedPlayer)
    {
    }
}
