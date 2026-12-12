using Common;
using Common.Network.Session;
using System;
using TaleWorlds.Core.ViewModelCollection.Information;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace GameInterface.Services.UI;

/// <summary>
/// Display data and selection command for one hosted standalone server lobby.
/// </summary>
public sealed class SteamLobbyListItemVM : ViewModel
{
    private const string CompatibleStatusColor = "#F4E1C4FF";
    private const string IncompatibleStatusColor = "#FF8080FF";

    private readonly Action<ulong> onJoin;

    public SteamLobbyListItemVM(
        ulong lobbyId,
        string ownerName,
        int connectedPlayers,
        int protocolVersion,
        string modVersion,
        bool passwordRequired,
        bool isCompatible,
        Action<ulong> onJoin)
    {
        LobbyId = lobbyId;
        OwnerName = ownerName?.Trim() ?? string.Empty;
        ConnectedPlayers = Math.Max(0, connectedPlayers);
        ProtocolVersion = protocolVersion;
        ModVersion = modVersion ?? string.Empty;
        PasswordRequired = passwordRequired;
        IsCompatible = isCompatible;
        this.onJoin = onJoin ?? throw new ArgumentNullException(nameof(onJoin));

        TextObject hintText;
        if (!ModInformation.MatchesBuildVersion(ModVersion))
        {
            string hostVersion = string.IsNullOrWhiteSpace(ModVersion)
                ? new TextObject("{=str_coop_connect_unknown_version}unknown").ToString()
                : ModVersion;
            hintText = new TextObject("{=str_coop_connect_version_mismatch}The host's version is {HOST_VERSION} while your version is {LOCAL_VERSION}.")
                .SetTextVariable("HOST_VERSION", hostVersion)
                .SetTextVariable("LOCAL_VERSION", ModInformation.BuildVersion);
        }
        else
        {
            hintText = new TextObject("{=str_coop_connect_protocol_mismatch}The host's protocol version is {HOST_VERSION} while your protocol version is {LOCAL_VERSION}.")
                .SetTextVariable("HOST_VERSION", ProtocolVersion)
                .SetTextVariable("LOCAL_VERSION", Common.Network.Session.SessionJoinInfo.CurrentVersion);
        }
        StatusHint = new HintViewModel(hintText);
    }

    public ulong LobbyId { get; }
    public string OwnerName { get; }
    public int ConnectedPlayers { get; }
    public int ProtocolVersion { get; }
    public string ModVersion { get; }
    public bool PasswordRequired { get; }
    public bool IsCompatible { get; }

    [DataSourceProperty]
    public string HostText => !string.IsNullOrWhiteSpace(OwnerName)
        ? OwnerName
        : new TextObject("{=str_coop_connect_unknown_host}Unknown host").ToString();

    [DataSourceProperty]
    public string ConnectedPlayersText => ConnectedPlayers.ToString();

    [DataSourceProperty]
    public string StatusText => IsCompatible
        ? new TextObject("{=str_coop_connect_compatible}Compatible").ToString()
        : IncompatibleText;

    [DataSourceProperty]
    public string IncompatibleHintText => IncompatibleText + " (i)";

    private static string IncompatibleText => new TextObject("{=str_coop_connect_incompatible}Incompatible").ToString();

    [DataSourceProperty]
    public string StatusColor => IsCompatible ? CompatibleStatusColor : IncompatibleStatusColor;

    [DataSourceProperty]
    public string PasswordText => PasswordRequired
        ? new TextObject("{=str_coop_connect_password_required}Password required").ToString()
        : new TextObject("{=str_coop_connect_no_password}No password").ToString();

    [DataSourceProperty]
    public bool IsCompatibleStatusVisible => IsCompatible;

    [DataSourceProperty]
    public bool IsStatusHintVisible => !IsCompatible;

    [DataSourceProperty]
    public HintViewModel StatusHint { get; }

    [DataSourceProperty]
    public bool IsJoinDisabled => !IsCompatible;

    public void ExecuteJoin()
    {
        if (!IsCompatible) return;

        onJoin(LobbyId);
    }

    public bool Shows(SteamLobbySummary lobby)
    {
        return lobby.LobbyId == LobbyId &&
               (lobby.OwnerName?.Trim() ?? string.Empty) == OwnerName &&
               Math.Max(0, lobby.ConnectedPlayers) == ConnectedPlayers &&
               lobby.ProtocolVersion == ProtocolVersion &&
               (lobby.ModVersion ?? string.Empty) == ModVersion &&
               lobby.PasswordRequired == PasswordRequired;
    }
}
