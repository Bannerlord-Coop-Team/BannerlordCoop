using Common.Logging;
using Common.Messaging;
using Coop.Core.Client.Messages;
using Coop.Core.Common;
using GameInterface.Services.GameState.Interfaces;
using LiteNetLib;
using Serilog;
using System;
using Coop.Core.Common.Network;
using TaleWorlds.Localization;

namespace Coop.Core.Client.Services.Connection.Handlers;

internal class DisconnectHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<DisconnectHandler>();

    private readonly IMessageBroker messageBroker;
    private readonly ICoopFinalizer coopFinalizer;
    private readonly IGameStateInterface gameStateInterface;

    public DisconnectHandler(IMessageBroker messageBroker, ICoopFinalizer coopFinalizer, IGameStateInterface gameStateInterface)
    {
        this.messageBroker = messageBroker;
        this.coopFinalizer = coopFinalizer;
        this.gameStateInterface = gameStateInterface;
        messageBroker.Subscribe<NetworkDisconnected>(Handle);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<NetworkDisconnected>(Handle);
    }

    private void Handle(MessagePayload<NetworkDisconnected> obj)
    {
        string message = GetDisconnectMessage(obj.What.DisconnectInfo.Reason, obj.What.ServerReason);

        // The state's MainMenuEntered handler can finalize first (in character creation, on the next tick),
        // so every finalize in this session shows this message.
        coopFinalizer.SetCloseText(message);

        try
        {
            gameStateInterface.GoToMainMenu();
            coopFinalizer.Finalize(message);
        }
        catch (OperationCanceledException)
        {
            // A teardown ended the session first. On the map that is CoopMod.OnGameEnd, which shows no popup.
            coopFinalizer.ShowCloseText();
            Logger.Information("The co-op session ended while returning to the main menu after a disconnect ({Reason})",
                obj.What.ServerReason ?? obj.What.DisconnectInfo.Reason.ToString());
        }
    }

    private static string GetDisconnectMessage(DisconnectReason reason, string serverReason)
    {
        switch (serverReason)
        {
            case DisconnectReasons.JoinReplayAppliedTimeout:
                return new TextObject("{=str_coop_connection_join_replay_timeout}Joining the campaign timed out while synchronizing.\nThe server stopped this join to keep the campaign responsive. Please try again.").ToString();
            case DisconnectReasons.JoinBaselineLimit:
                return new TextObject("{=str_coop_connection_join_baseline_limit}Joining the campaign failed because it could not be synchronized after repeated attempts.\nMake sure your mods and save match the server's, then try again.").ToString();
            case DisconnectReasons.JoinReplayQueueLimit:
                return new TextObject("{=str_coop_connection_join_queue_limit}Joining the campaign stopped because its synchronization queue exceeded the safety limit.\nPlease try again.").ToString();
            case DisconnectReasons.JoinCampaignEntryTimeout:
                return new TextObject("{=str_coop_connection_join_entry_timeout}Joining the campaign timed out while loading the transferred save.\nThe server stopped this join to keep the campaign responsive. Please try again.").ToString();
            case DisconnectReasons.ServerRestarting:
                return new TextObject("{=str_coop_connection_server_restarting}The server is restarting. Try again in a few minutes.").ToString();
            case DisconnectReasons.BattleHostUnresponsive:
                return new TextObject("{=str_coop_connection_battle_host_unresponsive}The server lost contact with you while you were hosting a battle, so another player took it over.\nRejoin the campaign to continue.").ToString();
        }

        return reason == DisconnectReason.Timeout
            ? new TextObject("{=str_coop_connection_timed_out}Connection to the co-op server timed out.\nCheck your internet connection and try joining again.").ToString()
            : new TextObject("{=str_coop_connection_disconnected}You have been Disconnected").ToString();
    }
}
