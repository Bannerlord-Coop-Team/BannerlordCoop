using Common.Logging;
using Common.Messaging;
using Common.Network;
using Common.Network.Session;
using Common.Network.Session.Messages;
using GameInterface.Services.UI.CoopOptions;
using GameInterface.Services.UI.Donate;
using GameInterface.Services.UI.Messages;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Serialization;
using Serilog;
using TaleWorlds.Core.ViewModelCollection.Information;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using TaleWorlds.ScreenSystem;

namespace GameInterface.Services.UI;
/// <summary>
/// Available password-status filters for hosted steam lobbies
/// </summary>
public enum SteamLobbyPasswordFilter
{
    Any,
    NoPassword,
    PasswordRequired,
}

/// <summary>View model for direct connection and public standalone Steam-lobby discovery.</summary>
public class CoopConnectMenuVM : ViewModel, IDisposable
{
    private static readonly ILogger Logger = LogManager.GetLogger<CoopConnectMenuVM>();

    public const string DirectTabId = "direct";
    public const string SteamLobbiesTabId = "steam_lobbies";
    public const string OptionsTabId = "Connection";
    public const string OptionsSectionId = "DirectConnection";
    public const int SteamLobbyPageSize = 4;

    private const string DefaultServerAddress = "localhost";
    private const int DefaultConnectionPort = 4200;
    private static string SearchingStatusText => new TextObject("{=str_coop_connect_searching_lobbies}Searching for hosted Steam lobbies...").ToString();

    public event Action SteamLobbiesTabActivated;

    private readonly ISteamLobbyBrowser steamLobbyBrowser;
    private readonly IMessageBroker messageBroker;
    private readonly ICoopOptionsStore optionsStore;
    private readonly List<SteamLobbyListItemVM> discoveredSteamLobbies = new();

    private CoopConnectionTabVM selectedTab;
    private string steamLobbyHostSearchText = string.Empty;
    private SteamLobbyPasswordFilter steamLobbyPasswordFilter;
    private int minimumSteamLobbyPlayers;
    private string steamLobbyStatusText = string.Empty;
    private bool isRefreshingSteamLobbies;
    private bool disposed;
    private int lobbyRequestGeneration;
    private int filteredSteamLobbyCount;
    private long filteredSteamLobbyPlayerCount;
    private int steamLobbyPageIndex;
    private bool isIpHidden = true;

    public string JoinButtonText => new TextObject("{=str_coop_connect_join}Join").ToString();
    public string RefreshButtonText => new TextObject("{=str_coop_connect_refresh}Refresh").ToString();
    public string SearchButtonText => new TextObject("{=str_coop_connect_search}Search").ToString();
    public string PreviousPageButtonText => new TextObject("{=str_coop_connect_previous_page}Previous").ToString();
    public string NextPageButtonText => new TextObject("{=str_coop_connect_next_page}Next").ToString();
    public string DiscordButtonText => new TextObject("{=str_coop_common_discord}Discord").ToString();
    public string RentServerButtonText => new TextObject("{=str_coop_common_rent_server}Rent a Server").ToString();
    public string DonateButtonText => new TextObject("{=str_coop_common_donate}Donate").ToString();
    public string CreditsButtonText => new TextObject("{=str_coop_common_credits}Credits").ToString();
    public string MovieTextHeader => new TextObject("{=str_coop_connect_header}Join Co-op Sandbox").ToString();
    public string CommunityText => new TextObject("{=str_coop_common_join_community}Join the Community").ToString();
    public string SteamLobbiesHeaderText =>
        new TextObject("{=str_coop_connect_lobbies_header}Hosted Steam Servers ({SERVER_COUNT} servers; {PLAYER_COUNT} players)")
            .SetTextVariable("SERVER_COUNT", filteredSteamLobbyCount)
            .SetTextVariable("PLAYER_COUNT", filteredSteamLobbyPlayerCount.ToString())
            .ToString();
    public string SteamLobbyPageText =>
        new TextObject("{=str_coop_connect_lobby_page}Page {CURRENT_PAGE} of {PAGE_COUNT}")
            .SetTextVariable("CURRENT_PAGE", CurrentSteamLobbyPage)
            .SetTextVariable("PAGE_COUNT", SteamLobbyPageCount)
            .ToString();
    public string DirectConnectionHeaderText => new TextObject("{=str_coop_connect_direct_header}Direct Connection").ToString();
    public int CurrentSteamLobbyPage => filteredSteamLobbyCount == 0 ? 0 : steamLobbyPageIndex + 1;
    public int SteamLobbyPageCount => filteredSteamLobbyCount == 0
        ? 0
        : ((filteredSteamLobbyCount - 1) / SteamLobbyPageSize) + 1;
    public string HostSearchLabelText => new TextObject("{=str_coop_connect_host_name}Host Name").ToString();
    public string HostSearchPlaceholderText => new TextObject("{=str_coop_connect_host_search_placeholder}Type a host name...").ToString();
    public string PasswordFilterLabelText => new TextObject("{=str_coop_connect_password_filter}Password").ToString();
    public string MinimumPlayersFilterLabelText => new TextObject("{=str_coop_connect_minimum_players}Minimum Players").ToString();
    public string HostColumnText => new TextObject("{=str_coop_connect_host_name}Host Name").ToString();
    public string ConnectedPlayersColumnText => new TextObject("{=str_coop_connect_connected_players}Connected Players").ToString();
    public string PasswordColumnText => new TextObject("{=str_coop_connect_access}Access").ToString();
    public string CompatibilityColumnText => new TextObject("{=str_coop_connect_status}Status").ToString();
    public string IpText => new TextObject("{=str_coop_connect_server_address}Server Address:").ToString();
    public string PasswordText => new TextObject("{=str_coop_connect_password_label}Password:").ToString();

    [DataSourceProperty]
    public HintViewModel ServerAddressHint { get; } = new HintViewModel(new TextObject(
        "{=str_coop_connect_server_address_hint}The co-op server's IP address or host name. Add a custom port after a colon, such as localhost:4300. Port 4200 is used when omitted."));

    [DataSourceProperty]
    public HintViewModel PasswordHint { get; } = new HintViewModel(new TextObject(
        "{=str_coop_connect_password_hint}The session password set by the host. Leave empty if the host has not set one."));

    [DataSourceProperty]
    public string PasswordFilterButtonText => SteamLobbyPasswordFilter switch
    {
        SteamLobbyPasswordFilter.NoPassword => new TextObject("{=str_coop_connect_filter_no_password}No Password").ToString(),
        SteamLobbyPasswordFilter.PasswordRequired => new TextObject("{=str_coop_connect_filter_password_required}Password Required").ToString(),
        _ => new TextObject("{=str_coop_connect_filter_any_password}Any Password").ToString(),
    };

    public string connectIP = DefaultServerAddress;
    public string connectPassword = "";

    public CoopConnectMenuVM()
        : this(SessionDiscovery.SteamLobbyBrowser, MessageBroker.Instance, new CoopOptionsStore())
    {
    }

    public CoopConnectMenuVM(ISteamLobbyBrowser steamLobbyBrowser, IMessageBroker messageBroker)
        : this(steamLobbyBrowser, messageBroker, new CoopOptionsStore())
    {
    }

    public CoopConnectMenuVM(
        ISteamLobbyBrowser steamLobbyBrowser,
        IMessageBroker messageBroker,
        ICoopOptionsStore optionsStore)
    {
        this.steamLobbyBrowser = steamLobbyBrowser;
        this.messageBroker = messageBroker ?? throw new ArgumentNullException(nameof(messageBroker));
        this.optionsStore = optionsStore ?? throw new ArgumentNullException(nameof(optionsStore));
        connectIP = LoadLastServerAddress();

        Tabs = new MBBindingList<CoopConnectionTabVM>
        {
            new CoopConnectionTabVM(DirectTabId, new TextObject("{=str_coop_connect_tab_direct}Direct").ToString(), SelectTab),
            new CoopConnectionTabVM(SteamLobbiesTabId, new TextObject("{=str_coop_connect_tab_steam_lobbies}Steam Lobbies").ToString(), SelectTab),
        };
        SteamLobbies = new MBBindingList<SteamLobbyListItemVM>();

        SelectTab(Tabs[0]);
    }

    [DataSourceProperty]
    public MBBindingList<CoopConnectionTabVM> Tabs { get; }

    [DataSourceProperty]
    public MBBindingList<SteamLobbyListItemVM> SteamLobbies { get; }

    [DataSourceProperty]
    public SteamLobbyPasswordFilter SteamLobbyPasswordFilter
    {
        get => steamLobbyPasswordFilter;
        private set
        {
            if (steamLobbyPasswordFilter == value) return;
            steamLobbyPasswordFilter = value;
            OnPropertyChanged(nameof(SteamLobbyPasswordFilter));
            OnPropertyChanged(nameof(PasswordFilterButtonText));

            if (!disposed)
            {
                ApplySteamLobbyHostFilter(resetPage: true);
            }
        }
    }
    [DataSourceProperty]
    public int MinimumSteamLobbyPlayers
    {
        get => minimumSteamLobbyPlayers;
        set
        {
            value = Math.Max(0, value);
            if (minimumSteamLobbyPlayers == value) return;

            minimumSteamLobbyPlayers = value;
            OnPropertyChanged(nameof(MinimumSteamLobbyPlayers));

            if (!disposed)
            {
                ApplySteamLobbyHostFilter(resetPage: true);
            }
        }
    }
    [DataSourceProperty]
    public string SteamLobbyHostSearchText
    {
        get => steamLobbyHostSearchText;
        set
        {
            value ??= string.Empty;
            if (steamLobbyHostSearchText == value) return;

            steamLobbyHostSearchText = value;
            OnPropertyChanged(nameof(SteamLobbyHostSearchText));

            if (!disposed)
            {
                ApplySteamLobbyHostFilter(resetPage: true);
            }
        }
    }

    [DataSourceProperty]
    public CoopConnectionTabVM SelectedTab
    {
        get => selectedTab;
        private set
        {
            if (selectedTab == value) return;

            selectedTab = value;
            OnPropertyChanged(nameof(SelectedTab));
            OnPropertyChanged(nameof(IsDirectTabVisible));
            OnPropertyChanged(nameof(IsSteamLobbiesTabVisible));
        }
    }

    [DataSourceProperty]
    public bool IsDirectTabVisible => SelectedTab?.Id == DirectTabId;

    [DataSourceProperty]
    public bool IsSteamLobbiesTabVisible => SelectedTab?.Id == SteamLobbiesTabId;

    [DataSourceProperty]
    public bool IsRefreshingSteamLobbies
    {
        get => isRefreshingSteamLobbies;
        private set
        {
            if (isRefreshingSteamLobbies == value) return;

            isRefreshingSteamLobbies = value;
            OnPropertyChanged(nameof(IsRefreshingSteamLobbies));
            OnPropertyChanged(nameof(IsRefreshSteamLobbiesDisabled));
        }
    }

    [DataSourceProperty]
    public bool IsRefreshSteamLobbiesDisabled => steamLobbyBrowser == null || IsRefreshingSteamLobbies;

    [DataSourceProperty]
    public bool IsSteamLobbyPaginationVisible => SteamLobbyPageCount > 1;

    [DataSourceProperty]
    public bool IsPreviousSteamLobbyPageDisabled => steamLobbyPageIndex == 0;

    [DataSourceProperty]
    public bool IsNextSteamLobbyPageDisabled => steamLobbyPageIndex >= SteamLobbyPageCount - 1;

    [DataSourceProperty]
    public string SteamLobbyStatusText
    {
        get => steamLobbyStatusText;
        private set
        {
            value ??= string.Empty;
            if (steamLobbyStatusText == value) return;

            steamLobbyStatusText = value;
            OnPropertyChanged(nameof(SteamLobbyStatusText));
            OnPropertyChanged(nameof(IsSteamLobbyStatusVisible));
        }
    }

    [DataSourceProperty]
    public bool IsSteamLobbyStatusVisible => !string.IsNullOrEmpty(SteamLobbyStatusText);

    [DataSourceProperty]
    public string Ip
    {
        get => connectIP;
        set
        {
            if (value == connectIP) return;

            connectIP = value;
            OnPropertyChanged(nameof(Ip));
        }
    }

    // Hidden by default so streams and screenshots don't leak the host's address.
    [DataSourceProperty]
    public bool IsIpHidden
    {
        get => isIpHidden;
        private set
        {
            if (isIpHidden == value) return;

            isIpHidden = value;
            OnPropertyChanged(nameof(IsIpHidden));
            OnPropertyChanged(nameof(IpVisibilityButtonText));
        }
    }

    [DataSourceProperty]
    public string IpVisibilityButtonText => IsIpHidden
        ? new TextObject("{=str_coop_connect_show}Show").ToString()
        : new TextObject("{=str_coop_connect_hide}Hide").ToString();

    [DataSourceProperty]
    public string Password
    {
        get => connectPassword;
        set
        {
            if (value == connectPassword) return;

            connectPassword = value;
            OnPropertyChanged(nameof(Password));
        }
    }

    public void ActionToggleIpVisibility()
    {
        IsIpHidden = !IsIpHidden;
    }

    public void ActionCycleSteamLobbyPasswordFilter()
    {
        if (disposed) return;

        SteamLobbyPasswordFilter = SteamLobbyPasswordFilter switch
        {
            SteamLobbyPasswordFilter.Any => SteamLobbyPasswordFilter.NoPassword,
            SteamLobbyPasswordFilter.NoPassword => SteamLobbyPasswordFilter.PasswordRequired,
            _ => SteamLobbyPasswordFilter.Any,
        };
    }
    public void ActionRefreshSteamLobbies()
    {
        if (disposed || IsRefreshingSteamLobbies) return;

        discoveredSteamLobbies.Clear();
        ClearSteamLobbyDisplay();

        if (steamLobbyBrowser == null)
        {
            SteamLobbyStatusText = new TextObject("{=str_coop_connect_discovery_unavailable}Steam lobby discovery is unavailable.").ToString();
            return;
        }

        int generation = ++lobbyRequestGeneration;
        IsRefreshingSteamLobbies = true;
        SteamLobbyStatusText = SearchingStatusText;

        try
        {
            steamLobbyBrowser.RequestLobbies(
                (lobbies, error) => CompleteLobbyRefresh(generation, lobbies, error),
                lobbies => ShowPartialLobbyRefresh(generation, lobbies));
        }
        catch (Exception ex)
        {
            CompleteLobbyRefresh(generation, Array.Empty<SteamLobbySummary>(),
                new TextObject("{=str_coop_connect_search_failed}Could not search Steam lobbies: {ERROR}")
                    .SetTextVariable("ERROR", ex.Message).ToString());
        }
    }

    public void ActionSearchSteamLobbies()
    {
        if (disposed) return;

        ApplySteamLobbyHostFilter(resetPage: true);
    }

    public void ActionPreviousSteamLobbyPage()
    {
        if (disposed || IsPreviousSteamLobbyPageDisabled) return;

        steamLobbyPageIndex--;
        ApplySteamLobbyHostFilter(resetPage: false);
    }

    public void ActionNextSteamLobbyPage()
    {
        if (disposed || IsNextSteamLobbyPageDisabled) return;

        steamLobbyPageIndex++;
        ApplySteamLobbyHostFilter(resetPage: false);
    }

    public void ActionConnect()
    {
        if (!TryParseServerAddress(connectIP, out var host, out var port))
        {
            InformationManager.DisplayMessage(new InformationMessage(
                new TextObject("{=str_coop_connect_invalid_address}ERROR: Enter a valid server address with an optional port").ToString()));
            return;
        }

        if (!ConnectionPassword.IsValid(connectPassword))
        {
            InformationManager.DisplayMessage(new InformationMessage(
                new TextObject("{=str_coop_connect_password_too_long}ERROR: The password cannot exceed {MAX_LENGTH} characters")
                    .SetTextVariable("MAX_LENGTH", ConnectionPassword.MaxLength).ToString()));
            return;
        }

        try
        {
            bool steamInvites = SessionDiscovery.SteamAvailable && IsLoopbackAddress(host);

            IPAddress ip;

            if (IPAddress.TryParse(host, out var enteredIp))
            {
                ip = enteredIp;
            }
            else
            {
                var addresses = Dns.GetHostAddresses(host);
                ip = addresses.FirstOrDefault(x => x.AddressFamily == AddressFamily.InterNetwork);

                if (ip == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage(
                        new TextObject("{=str_coop_connect_no_ipv4}ERROR: No IPv4 address found for host").ToString()));
                    return;
                }
            }

            messageBroker.Publish(this, new AttemptJoin(ip, port, connectPassword, steamInvites));
            SaveLastServerAddress();
        }
        catch (Exception ex)
        {
            InformationManager.DisplayMessage(new InformationMessage(
                new TextObject("{=str_coop_connect_resolve_failed}ERROR: The connection address could not be resolved: {ERROR}")
                    .SetTextVariable("ERROR", ex.Message).ToString()));
        }
    }

    public void ActionCancel()
    {
        ScreenManager.PopScreen();
    }

    public void ActionDiscord() => CommunityLinks.OpenDiscord();

    // Opens the Patreon checkout for the tier that includes a rented server.
    public void ActionRentServer() => CommunityLinks.OpenRentServer();

    // Opens a popup listing the individual donation platforms above a close button.
    public void ActionDonate() => CommunityLinks.ShowDonatePopup();

    // Opens a popup listing contributor, community, and supporter names.
    public void ActionCredits() => CommunityLinks.ShowCreditsPopup();

    public void Dispose()
    {
        if (disposed) return;

        disposed = true;
        lobbyRequestGeneration++;
        IsRefreshingSteamLobbies = false;
        discoveredSteamLobbies.Clear();
        ClearSteamLobbyDisplay();
    }

    private void SelectTab(CoopConnectionTabVM tab)
    {
        if (disposed || tab == null || SelectedTab == tab) return;

        if (SelectedTab != null)
        {
            SelectedTab.IsSelected = false;
        }

        SelectedTab = tab;
        SelectedTab.IsSelected = true;

        if (SelectedTab.Id == SteamLobbiesTabId)
        {
            SteamLobbiesTabActivated?.Invoke();
            ActionRefreshSteamLobbies();
        }
    }

    private void CompleteLobbyRefresh(
        int generation,
        IReadOnlyList<SteamLobbySummary> lobbies,
        string error)
    {
        if (disposed || generation != lobbyRequestGeneration) return;

        IsRefreshingSteamLobbies = false;

        if (!string.IsNullOrWhiteSpace(error))
        {
            discoveredSteamLobbies.Clear();
            ClearSteamLobbyDisplay();
            SteamLobbyStatusText = error;
            return;
        }

        SetDiscoveredLobbies(lobbies);
        ApplySteamLobbyHostFilter(resetPage: false);
    }

    private void ShowPartialLobbyRefresh(int generation, IReadOnlyList<SteamLobbySummary> lobbies)
    {
        if (disposed || generation != lobbyRequestGeneration) return;

        SetDiscoveredLobbies(lobbies);
        ApplySteamLobbyHostFilter(resetPage: false);
    }

    // Reuses unchanged rows so a partial update doesn't rebuild the page the player is looking at.
    private void SetDiscoveredLobbies(IReadOnlyList<SteamLobbySummary> lobbies)
    {
        var shownLobbies = new Dictionary<ulong, SteamLobbyListItemVM>();
        foreach (var lobby in discoveredSteamLobbies)
        {
            shownLobbies[lobby.LobbyId] = lobby;
        }

        discoveredSteamLobbies.Clear();
        foreach (var lobby in lobbies ?? Array.Empty<SteamLobbySummary>())
        {
            if (lobby.LobbyId == 0) continue;

            discoveredSteamLobbies.Add(shownLobbies.TryGetValue(lobby.LobbyId, out var shown) && shown.Shows(lobby)
                ? shown
                : new SteamLobbyListItemVM(
                    lobby.LobbyId,
                    lobby.OwnerName,
                    lobby.ConnectedPlayers,
                    lobby.ProtocolVersion,
                    lobby.ModVersion,
                    lobby.PasswordRequired,
                    lobby.IsCompatible,
                    RequestSteamLobbyJoin));
        }
    }

    private void ApplySteamLobbyHostFilter(bool resetPage)
    {
        string searchText = SteamLobbyHostSearchText.Trim();
        var filteredLobbies = discoveredSteamLobbies
            .Where(lobby => searchText.Length == 0 ||
                            lobby.HostText.IndexOf(searchText, StringComparison.OrdinalIgnoreCase) >= 0)
            .Where(MatchesSteamLobbyPasswordFilter)
            .Where(lobby => lobby.ConnectedPlayers >= MinimumSteamLobbyPlayers)
            .ToList();

        filteredSteamLobbyCount = filteredLobbies.Count;
        filteredSteamLobbyPlayerCount = filteredLobbies.Sum(
            lobby => (long)lobby.ConnectedPlayers);
        if (resetPage)
        {
            steamLobbyPageIndex = 0;
        }
        else
        {
            steamLobbyPageIndex = Math.Min(steamLobbyPageIndex, Math.Max(0, SteamLobbyPageCount - 1));
        }

        var pageLobbies = filteredLobbies
            .Skip(steamLobbyPageIndex * SteamLobbyPageSize)
            .Take(SteamLobbyPageSize)
            .ToList();
        if (!pageLobbies.SequenceEqual(SteamLobbies))
        {
            SteamLobbies.Clear();
            foreach (var lobby in pageLobbies)
            {
                SteamLobbies.Add(lobby);
            }
        }

        NotifySteamLobbyDisplayChanged();

        if (IsRefreshingSteamLobbies)
        {
            SteamLobbyStatusText = SearchingStatusText;
        }
        else if (filteredSteamLobbyCount > 0)
        {
            SteamLobbyStatusText = string.Empty;
        }
        else if (discoveredSteamLobbies.Count == 0)
        {
            SteamLobbyStatusText = new TextObject("{=str_coop_connect_no_lobbies}No hosted Steam lobbies were found.").ToString();
        }
        else
        {
            SteamLobbyStatusText = new TextObject("{=str_coop_connect_no_matching_lobbies}No hosted Steam lobbies match the current filters.").ToString();
        }
    }

    private bool MatchesSteamLobbyPasswordFilter(SteamLobbyListItemVM lobby)
    {
        return SteamLobbyPasswordFilter switch
        {
            SteamLobbyPasswordFilter.NoPassword => !lobby.PasswordRequired,
            SteamLobbyPasswordFilter.PasswordRequired => lobby.PasswordRequired,
            _ => true,
        };
    }

    private void ClearSteamLobbyDisplay()
    {
        filteredSteamLobbyCount = 0;
        filteredSteamLobbyPlayerCount = 0;
        steamLobbyPageIndex = 0;
        SteamLobbies.Clear();
        NotifySteamLobbyDisplayChanged();
    }

    private void NotifySteamLobbyDisplayChanged()
    {
        OnPropertyChanged(nameof(SteamLobbiesHeaderText));
        OnPropertyChanged(nameof(SteamLobbyPageText));
        OnPropertyChanged(nameof(CurrentSteamLobbyPage));
        OnPropertyChanged(nameof(SteamLobbyPageCount));
        OnPropertyChanged(nameof(IsSteamLobbyPaginationVisible));
        OnPropertyChanged(nameof(IsPreviousSteamLobbyPageDisabled));
        OnPropertyChanged(nameof(IsNextSteamLobbyPageDisabled));
    }

    private void RequestSteamLobbyJoin(ulong lobbyId)
    {
        if (disposed || lobbyId == 0) return;

        messageBroker.Publish(this, new JoinSteamLobby(lobbyId));
    }

    private string LoadLastServerAddress()
    {
        try
        {
            var options = optionsStore.LoadOrDefault();
            if (options.TryGetSection(
                    OptionsTabId,
                    OptionsSectionId,
                    out DirectConnectionOptions saved) &&
                TryParseServerAddress(saved.LastServerAddress, out _, out _))
            {
                return saved.LastServerAddress.Trim();
            }
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Last direct connection address could not be loaded");
        }

        return DefaultServerAddress;
    }

    private void SaveLastServerAddress()
    {
        try
        {
            var options = optionsStore.LoadOrDefault();
            options.SetSection(
                OptionsTabId,
                OptionsSectionId,
                new DirectConnectionOptions { LastServerAddress = connectIP.Trim() });
            optionsStore.Save(options);
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Last direct connection address could not be saved");
        }
    }

    public static bool TryParseServerAddress(string enteredAddress, out string host, out int port)
    {
        host = string.Empty;
        port = DefaultConnectionPort;

        if (string.IsNullOrWhiteSpace(enteredAddress)) return false;

        string address = enteredAddress.Trim();
        if (address[0] == '[')
        {
            int closingBracket = address.IndexOf(']');
            if (closingBracket <= 1) return false;

            host = address.Substring(1, closingBracket - 1);
            string suffix = address.Substring(closingBracket + 1);
            if (suffix.Length == 0) return true;

            return suffix[0] == ':' && TryParsePort(suffix.Substring(1), out port);
        }

        int firstColon = address.IndexOf(':');
        int lastColon = address.LastIndexOf(':');
        if (firstColon >= 0 && firstColon == lastColon)
        {
            host = address.Substring(0, firstColon).Trim();
            return host.Length > 0 && TryParsePort(address.Substring(firstColon + 1), out port);
        }

        if (firstColon >= 0 && !IPAddress.TryParse(address, out _)) return false;

        host = address;
        return true;
    }

    private static bool TryParsePort(string enteredPort, out int port)
    {
        return int.TryParse(enteredPort, out port) &&
            port > IPEndPoint.MinPort && port <= IPEndPoint.MaxPort;
    }

    private static bool IsLoopbackAddress(string address)
    {
        return string.Equals(address, "localhost", StringComparison.OrdinalIgnoreCase) ||
            (IPAddress.TryParse(address, out var ip) && IPAddress.IsLoopback(ip));
    }
}

/// <summary>Persisted address from the last direct connection attempt.</summary>
public class DirectConnectionOptions
{
    [JsonPropertyName("lastServerAddress")]
    public string LastServerAddress { get; set; }
}
