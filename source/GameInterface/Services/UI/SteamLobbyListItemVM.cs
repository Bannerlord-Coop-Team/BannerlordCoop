using Common;
using Common.Network.Session;
using GameInterface.Localization;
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
    private static TextObject UnknownHostText => new TextObject("{=str_coop_connect_unknown_host}Unknown host");
    private static TextObject UnknownVersionText => new TextObject("{=str_coop_connect_unknown_version}unknown");
    private static TextObject CompatibleText => new TextObject("{=str_coop_connect_compatible}Compatible");
    private static TextObject IncompatibleText => new TextObject("{=str_coop_connect_incompatible}Incompatible");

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
            TextObject hostVersion = string.IsNullOrWhiteSpace(ModVersion) ? UnknownVersionText : LiteralText.From(ModVersion);
            hintText = new TextObject("{=str_coop_connect_version_mismatch}The host's version is {HOST_VERSION} while your version is {LOCAL_VERSION}.")
                .SetTextVariable("HOST_VERSION", hostVersion)
                .SetTextVariable("LOCAL_VERSION", LiteralText.From(ModInformation.BuildVersion));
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
    public string HostText => string.IsNullOrWhiteSpace(OwnerName) ? UnknownHostText.ToString() : OwnerName;

    [DataSourceProperty]
    public string ConnectedPlayersText => ConnectedPlayers.ToString();

    [DataSourceProperty]
    public string StatusText => (IsCompatible ? CompatibleText : IncompatibleText).ToString();

    // Untranslated info-icon marker, matching the "(i)" glyph in CoopConnectionUIMovie.xml.
    [DataSourceProperty]
    public string IncompatibleHintText => IncompatibleText.ToString() + " (i)";

    [DataSourceProperty]
    public string StatusColor => IsCompatible ? CompatibleStatusColor : IncompatibleStatusColor;

    [DataSourceProperty]
    public string PasswordText => (PasswordRequired ? CoopMenuTexts.PasswordRequired : CoopMenuTexts.NoPassword).ToString();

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
