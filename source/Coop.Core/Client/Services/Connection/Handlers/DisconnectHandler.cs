using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using Coop.Core.Client.Messages;
using Coop.Core.Common;
using GameInterface.Localization;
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
    private readonly IDisconnectReasonFormat reasonFormat;

    public DisconnectHandler(
        IMessageBroker messageBroker,
        ICoopFinalizer coopFinalizer,
        IGameStateInterface gameStateInterface,
        IDisconnectReasonFormat reasonFormat)
    {
        this.messageBroker = messageBroker;
        this.coopFinalizer = coopFinalizer;
        this.gameStateInterface = gameStateInterface;
        this.reasonFormat = reasonFormat;
        messageBroker.Subscribe<NetworkDisconnected>(Handle);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<NetworkDisconnected>(Handle);
    }

    private void Handle(MessagePayload<NetworkDisconnected> obj)
    {
        // Not rendered here: this runs on the poller, and the popup renders it on the game thread.
        TextObject message = GetDisconnectText(obj.What.DisconnectInfo.Reason, obj.What.ServerReason);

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

    private TextObject GetDisconnectText(DisconnectReason reason, string serverReason)
    {
        if (PeerTerminator.TryReadMessage(serverReason, out string message)) return LiteralText.From(message);

        switch (reasonFormat.ReadCode(serverReason, out string detail))
        {
            case DisconnectReasons.JoinReplayAppliedTimeout:
                return new TextObject("{=str_coop_connection_join_replay_timeout}" +
                    "Joining the campaign timed out while synchronizing.\nThe server stopped this join to keep the campaign responsive. Please try again.");
            case DisconnectReasons.JoinBaselineLimit:
                return new TextObject("{=str_coop_connection_join_baseline_limit}" +
                    "Joining the campaign failed because it could not be synchronized after repeated attempts.\nMake sure your mods and save match the server's, then try again.");
            case DisconnectReasons.JoinReplayQueueLimit:
                return new TextObject("{=str_coop_connection_join_queue_limit}" +
                    "Joining the campaign stopped because its synchronization queue exceeded the safety limit.\nPlease try again.");
            case DisconnectReasons.JoinCampaignEntryTimeout:
                return new TextObject("{=str_coop_connection_join_entry_timeout}" +
                    "Joining the campaign timed out while loading the transferred save.\nThe server stopped this join to keep the campaign responsive. Please try again.");
            case DisconnectReasons.ServerRestarting:
                return ConnectionTexts.ServerRestarting;
            case DisconnectReasons.BattleHostUnresponsive:
                return new TextObject("{=str_coop_connection_battle_host_unresponsive}" +
                    "The server lost contact with you while you were hosting a battle, so another player took it over.\nRejoin the campaign to continue.");
            case DisconnectReasons.PlayerBlacklisted:
                return WithReason(new TextObject("{=str_coop_connection_player_blacklisted}You are banned from this server."), detail);
            case DisconnectReasons.NotWhitelisted:
                return new TextObject("{=str_coop_connection_not_whitelisted}" +
                    "This server only lets in players on its whitelist.\nAsk the server owner to add you.");
            case DisconnectReasons.PlayerKicked:
                return WithReason(new TextObject("{=str_coop_connection_player_kicked}You were kicked from this server."), detail);
            case DisconnectReasons.AccessListUnreadable:
                return new TextObject("{=str_coop_connection_access_list_unreadable}" +
                    "The server's player list can't be read right now.\nAsk the server owner.");
        }

        if (reason == DisconnectReason.Timeout)
            return new TextObject("{=str_coop_connection_timed_out}" +
                "Connection to the co-op server timed out.\nCheck your internet connection and try joining again.");

        return new TextObject("{=str_coop_connection_disconnected}You have been Disconnected");
    }

    // Only the server owner's trimmed, possibly cut reason travels, so the sentence above it stays translated.
    private static TextObject WithReason(TextObject message, string reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) return message;

        return new TextObject("{=str_coop_connection_with_reason}{MESSAGE}\nReason: {REASON}")
            .SetTextVariable("MESSAGE", message)
            .SetTextVariable("REASON", LiteralText.From(reason));
    }
}
