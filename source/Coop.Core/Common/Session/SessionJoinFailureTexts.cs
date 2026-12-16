using Common;
using Common.Network.Session;
using Common.Network.Session.Messages;
using GameInterface.Localization;
using System;
using TaleWorlds.Localization;

namespace Coop.Core.Common.Session;

/// <summary>
/// The notice shown when a discovery-initiated join fails. Unrendered, so each use renders on the game thread.
/// </summary>
public static class SessionJoinFailureTexts
{
    public static TextObject For(SessionJoinFailed failure)
    {
        switch (failure.Reason)
        {
            case SessionJoinFailureReason.LobbyJoinFailed:
                return new TextObject("{=str_coop_session_join_lobby_join_failed}Could not join the Steam lobby");
            case SessionJoinFailureReason.NotCoopLobby:
                return new TextObject("{=str_coop_session_join_not_coop_lobby}This Steam lobby is not a co-op session");
            case SessionJoinFailureReason.HostNewerProtocol:
                return new TextObject("{=str_coop_session_join_host_newer_version}" +
                    "The host is running a newer co-op version; update your mod to join");
            case SessionJoinFailureReason.HostModVersionMissing:
                return new TextObject("{=str_coop_session_join_host_mod_version_missing}The host did not advertise a co-op mod version");
            case SessionJoinFailureReason.ModVersionMismatch:
                return new TextObject("{=str_coop_session_join_mod_version_mismatch}" +
                        "The host is running co-op mod {HOST_VERSION}; this client is running {CLIENT_VERSION}")
                    .SetTextVariable("HOST_VERSION", LiteralText.From(failure.HostModVersion))
                    .SetTextVariable("CLIENT_VERSION", LiteralText.From(ModInformation.BuildVersion));
            case SessionJoinFailureReason.InvalidPort:
                return new TextObject("{=str_coop_session_join_invalid_port}The co-op lobby has no valid port");
            case SessionJoinFailureReason.NoJoinableAddress:
                return new TextObject("{=str_coop_session_join_no_public_address}" +
                    "The host has not set a public address on their co-op screen, so this session cannot be joined yet");
            case SessionJoinFailureReason.LobbyReadFailed:
                return new TextObject("{=str_coop_session_join_lobby_read_failed}Could not read the Steam lobby");
            default:
                throw new ArgumentOutOfRangeException(nameof(failure), failure.Reason, null);
        }
    }
}
