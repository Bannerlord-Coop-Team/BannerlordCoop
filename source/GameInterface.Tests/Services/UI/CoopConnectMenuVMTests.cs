using Common;
using Common.Messaging;
using Coop.Api.Messaging;
using Common.Network.Session;
using GameInterface.Services.UI;
using GameInterface.Services.UI.CoopOptions;
using GameInterface.Services.UI.Messages;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace GameInterface.Tests.Services.UI;

public class CoopConnectMenuVMTests
{
    [Theory]
    [InlineData("localhost", "localhost", 4200)]
    [InlineData("localhost:4300", "localhost", 4300)]
    [InlineData("127.0.0.1:4400", "127.0.0.1", 4400)]
    [InlineData("::1", "::1", 4200)]
    [InlineData("[::1]:4500", "::1", 4500)]
    public void TryParseServerAddress_UsesAttachedPortOrDefault(
        string enteredAddress,
        string expectedHost,
        int expectedPort)
    {
        bool parsed = CoopConnectMenuVM.TryParseServerAddress(
            enteredAddress,
            out string host,
            out int port);

        Assert.True(parsed);
        Assert.Equal(expectedHost, host);
        Assert.Equal(expectedPort, port);
    }

    [Theory]
    [InlineData("")]
    [InlineData("localhost:")]
    [InlineData("localhost:0")]
    [InlineData("localhost:65536")]
    [InlineData("[::1]:invalid")]
    public void TryParseServerAddress_RejectsInvalidAddressesAndPorts(string enteredAddress)
    {
        Assert.False(CoopConnectMenuVM.TryParseServerAddress(
            enteredAddress,
            out _,
            out _));
    }

    [Theory]
    [InlineData("127.0.0.1", "127.0.0.1", 4200)]
    [InlineData("127.0.0.1:4300", "127.0.0.1", 4300)]
    // A sleeping rented server has no DNS name.
    [InlineData("5e3b8a52-6f0c-4d0e-9b0a-0f6f5a1c2d3e.bannerlordcoop.com:4300", "5e3b8a52-6f0c-4d0e-9b0a-0f6f5a1c2d3e.bannerlordcoop.com", 4300)]
    public void DirectConnect_PublishesAndSavesAttachedPortOrDefaultWithoutResolvingARentedServer(string enteredAddress, string expectedAddress, int expectedPort)
    {
        var browser = new TestSteamLobbyBrowser();
        var optionsStore = new TestCoopOptionsStore();
        using var messageBroker = new MessageBroker();
        AttemptJoin? publishedJoin = null;
        Action<MessagePayload<AttemptJoin>> capture = payload => publishedJoin = payload.What;
        messageBroker.Subscribe(capture);
        using var viewModel = new CoopConnectMenuVM(browser, messageBroker, optionsStore)
        {
            Ip = enteredAddress,
        };

        viewModel.ActionConnect();

        Assert.NotNull(publishedJoin);
        Assert.Equal(expectedAddress, publishedJoin.Address);
        Assert.Equal(expectedPort, publishedJoin.Port);
        Assert.True(optionsStore.LoadOrDefault().TryGetSection(
            CoopConnectMenuVM.OptionsTabId,
            CoopConnectMenuVM.OptionsSectionId,
            out DirectConnectionOptions saved));
        Assert.Equal(enteredAddress, saved.LastServerAddress);
    }

    [Fact]
    public void DirectConnect_LoadsLastSavedServerAddress()
    {
        var savedOptions = new CoopOptionsData();
        savedOptions.SetSection(
            CoopConnectMenuVM.OptionsTabId,
            CoopConnectMenuVM.OptionsSectionId,
            new DirectConnectionOptions { LastServerAddress = "203.0.113.7:4300" });
        var browser = new TestSteamLobbyBrowser();
        var optionsStore = new TestCoopOptionsStore(savedOptions);
        using var messageBroker = new MessageBroker();

        using var viewModel = new CoopConnectMenuVM(browser, messageBroker, optionsStore);

        Assert.Equal("203.0.113.7:4300", viewModel.Ip);
    }

    [Fact]
    public void SteamLobbyPages_SliceResultsAndStopAtBoundaries()
    {
        var browser = new TestSteamLobbyBrowser();
        using var messageBroker = new MessageBroker();
        using var viewModel = new CoopConnectMenuVM(browser, messageBroker);

        SelectSteamLobbiesTab(viewModel);
        browser.Complete(Enumerable.Range(1, 9)
            .Select(index => CreateLobby((ulong)index, $"Host {index}"))
            .ToArray());

        Assert.Equal(new[] { "Host 1", "Host 2", "Host 3", "Host 4" }, VisibleHosts(viewModel));
        Assert.Equal("Hosted Steam Servers (9 servers; 0 players)", viewModel.SteamLobbiesHeaderText);
        Assert.Equal("Page 1 of 3", viewModel.SteamLobbyPageText);
        Assert.True(viewModel.IsSteamLobbyPaginationVisible);
        Assert.True(viewModel.IsPreviousSteamLobbyPageDisabled);
        Assert.False(viewModel.IsNextSteamLobbyPageDisabled);

        viewModel.ActionPreviousSteamLobbyPage();
        Assert.Equal("Page 1 of 3", viewModel.SteamLobbyPageText);

        viewModel.ActionNextSteamLobbyPage();
        Assert.Equal(new[] { "Host 5", "Host 6", "Host 7", "Host 8" }, VisibleHosts(viewModel));
        Assert.Equal("Page 2 of 3", viewModel.SteamLobbyPageText);
        Assert.False(viewModel.IsPreviousSteamLobbyPageDisabled);
        Assert.False(viewModel.IsNextSteamLobbyPageDisabled);

        viewModel.ActionNextSteamLobbyPage();
        Assert.Equal(new[] { "Host 9" }, VisibleHosts(viewModel));
        Assert.Equal("Page 3 of 3", viewModel.SteamLobbyPageText);
        Assert.True(viewModel.IsNextSteamLobbyPageDisabled);

        viewModel.ActionNextSteamLobbyPage();
        Assert.Equal("Page 3 of 3", viewModel.SteamLobbyPageText);
    }

    [Fact]
    public void SteamLobbySearch_FiltersCompleteCollectionBeforePaginating()
    {
        var browser = new TestSteamLobbyBrowser();
        using var messageBroker = new MessageBroker();
        using var viewModel = new CoopConnectMenuVM(browser, messageBroker);

        SelectSteamLobbiesTab(viewModel);
        browser.Complete(
            CreateLobby(1, "Alpha One"),
            CreateLobby(2, "Other Two"),
            CreateLobby(3, "Alpha Three"),
            CreateLobby(4, "Other Four"),
            CreateLobby(5, "Alpha Five"),
            CreateLobby(6, "Other Six"),
            CreateLobby(7, "Alpha Seven"),
            CreateLobby(8, "Other Eight"),
            CreateLobby(9, "Alpha Nine"),
            CreateLobby(10, "Alpha Ten"));

        viewModel.SteamLobbyHostSearchText = "aLpHa";

        Assert.Equal(new[] { "Alpha One", "Alpha Three", "Alpha Five", "Alpha Seven" }, VisibleHosts(viewModel));
        Assert.Equal("Hosted Steam Servers (6 servers; 0 players)", viewModel.SteamLobbiesHeaderText);
        Assert.Equal("Page 1 of 2", viewModel.SteamLobbyPageText);

        viewModel.ActionNextSteamLobbyPage();
        Assert.Equal(new[] { "Alpha Nine", "Alpha Ten" }, VisibleHosts(viewModel));

        viewModel.ActionSearchSteamLobbies();
        Assert.Equal("Page 1 of 2", viewModel.SteamLobbyPageText);

        viewModel.SteamLobbyHostSearchText = "TEN";
        Assert.Equal("Alpha Ten", Assert.Single(viewModel.SteamLobbies).HostText);
        Assert.Equal("Hosted Steam Servers (1 servers; 0 players)", viewModel.SteamLobbiesHeaderText);
        Assert.False(viewModel.IsSteamLobbyPaginationVisible);

        viewModel.SteamLobbyHostSearchText = " ";
        Assert.Equal(new[] { "Alpha One", "Other Two", "Alpha Three", "Other Four" }, VisibleHosts(viewModel));
        Assert.Equal("Hosted Steam Servers (10 servers; 0 players)", viewModel.SteamLobbiesHeaderText);
        Assert.Equal("Page 1 of 3", viewModel.SteamLobbyPageText);
    }

    [Fact]
    public void SteamLobbyRefresh_ResetsAndKeepsPageStateValidWhenResultsShrink()
    {
        var browser = new TestSteamLobbyBrowser();
        using var messageBroker = new MessageBroker();
        using var viewModel = new CoopConnectMenuVM(browser, messageBroker);

        SelectSteamLobbiesTab(viewModel);
        browser.Complete(Enumerable.Range(1, 9)
            .Select(index => CreateLobby((ulong)index, $"Host {index}"))
            .ToArray());
        viewModel.ActionNextSteamLobbyPage();

        viewModel.ActionRefreshSteamLobbies();

        Assert.Equal("Hosted Steam Servers (0 servers; 0 players)", viewModel.SteamLobbiesHeaderText);
        Assert.Equal("Page 0 of 0", viewModel.SteamLobbyPageText);
        Assert.False(viewModel.IsSteamLobbyPaginationVisible);

        browser.Complete(CreateLobby(20, "New One"), CreateLobby(21, "New Two"));

        Assert.Equal(new[] { "New One", "New Two" }, VisibleHosts(viewModel));
        Assert.Equal("Hosted Steam Servers (2 servers; 0 players)", viewModel.SteamLobbiesHeaderText);
        Assert.Equal("Page 1 of 1", viewModel.SteamLobbyPageText);
        Assert.True(viewModel.IsPreviousSteamLobbyPageDisabled);
        Assert.True(viewModel.IsNextSteamLobbyPageDisabled);
    }

    [Fact]
    public void SteamLobbyRefresh_ShowsPartialResultsAndKeepsPageWhileSearching()
    {
        var browser = new TestSteamLobbyBrowser();
        using var messageBroker = new MessageBroker();
        using var viewModel = new CoopConnectMenuVM(browser, messageBroker);

        SelectSteamLobbiesTab(viewModel);
        var partial = Enumerable.Range(1, 5)
            .Select(index => CreateLobby((ulong)index, $"Host {index}"))
            .ToArray();
        browser.Progress(partial);

        Assert.Equal(new[] { "Host 1", "Host 2", "Host 3", "Host 4" }, VisibleHosts(viewModel));
        Assert.Equal("Searching for hosted Steam lobbies...", viewModel.SteamLobbyStatusText);
        Assert.True(viewModel.IsRefreshSteamLobbiesDisabled);
        Assert.False(viewModel.IsNextSteamLobbyPageDisabled);
        var firstRow = viewModel.SteamLobbies[0];

        viewModel.ActionNextSteamLobbyPage();
        Assert.Equal(new[] { "Host 5" }, VisibleHosts(viewModel));

        browser.Complete(partial.Concat(new[] { CreateLobby(6, "Host 6") }).ToArray());

        Assert.Equal(new[] { "Host 5", "Host 6" }, VisibleHosts(viewModel));
        Assert.Equal("Page 2 of 2", viewModel.SteamLobbyPageText);
        Assert.Equal(string.Empty, viewModel.SteamLobbyStatusText);
        Assert.False(viewModel.IsRefreshSteamLobbiesDisabled);

        viewModel.ActionPreviousSteamLobbyPage();
        Assert.Same(firstRow, viewModel.SteamLobbies[0]);
    }

    [Fact]
    public void SteamLobbyRefresh_CompletionUpdatesRowsWhoseLobbyChanged()
    {
        var browser = new TestSteamLobbyBrowser();
        using var messageBroker = new MessageBroker();
        using var viewModel = new CoopConnectMenuVM(browser, messageBroker);

        SelectSteamLobbiesTab(viewModel);
        browser.Progress(CreateLobby(1, "Host 1"), CreateLobby(2, "Host 2"));
        var unchangedRow = viewModel.SteamLobbies[1];

        browser.Complete(
            CreateLobby(1, "Host 1", connectedPlayers: 3, passwordRequired: true),
            CreateLobby(2, "Host 2"));

        Assert.Equal(3, viewModel.SteamLobbies[0].ConnectedPlayers);
        Assert.True(viewModel.SteamLobbies[0].PasswordRequired);
        Assert.Same(unchangedRow, viewModel.SteamLobbies[1]);
        Assert.Equal("Hosted Steam Servers (2 servers; 3 players)", viewModel.SteamLobbiesHeaderText);
    }

    [Fact]
    public void SteamLobbyRefresh_ErrorDiscardsPartialResults()
    {
        var browser = new TestSteamLobbyBrowser();
        using var messageBroker = new MessageBroker();
        using var viewModel = new CoopConnectMenuVM(browser, messageBroker);

        SelectSteamLobbiesTab(viewModel);
        browser.Progress(CreateLobby(1, "Host 1"));
        browser.Fail("Could not retrieve Steam lobbies");

        Assert.Empty(viewModel.SteamLobbies);
        Assert.Equal("Could not retrieve Steam lobbies", viewModel.SteamLobbyStatusText);

        viewModel.SteamLobbyHostSearchText = "Host";
        Assert.Empty(viewModel.SteamLobbies);
    }

    [Fact]
    public void SearchSteamLobbies_FiltersDisplayedHostNamesCaseInsensitively()
    {
        var browser = new TestSteamLobbyBrowser();
        using var messageBroker = new MessageBroker();
        using var viewModel = new CoopConnectMenuVM(browser, messageBroker);

        SelectSteamLobbiesTab(viewModel);
        browser.Complete(
            CreateLobby(1, "Mountain King", connectedPlayers: 3),
            CreateLobby(2, "River Trader"));

        viewModel.SteamLobbyHostSearchText = "tAiN k";
        viewModel.ActionSearchSteamLobbies();

        var match = Assert.Single(viewModel.SteamLobbies);
        Assert.Equal("Mountain King", match.HostText);
        Assert.Equal("3", match.ConnectedPlayersText);
        Assert.Equal("Hosted Steam Servers (1 servers; 3 players)", viewModel.SteamLobbiesHeaderText);
        Assert.Equal(string.Empty, viewModel.SteamLobbyStatusText);
        Assert.Equal(1, browser.RequestCount);
    }

    [Fact]
    public void SearchSteamLobbies_UsesDisplayedFallbackAndBlankSearchRestoresAllHosts()
    {
        var browser = new TestSteamLobbyBrowser();
        using var messageBroker = new MessageBroker();
        using var viewModel = new CoopConnectMenuVM(browser, messageBroker);

        SelectSteamLobbiesTab(viewModel);
        browser.Complete(
            CreateLobby(1, string.Empty),
            CreateLobby(2, "River Trader"));

        Assert.Equal("Hosted Steam Servers (2 servers; 0 players)", viewModel.SteamLobbiesHeaderText);

        viewModel.SteamLobbyHostSearchText = "UNKNOWN HOST";
        viewModel.ActionSearchSteamLobbies();

        Assert.Equal("Unknown host", Assert.Single(viewModel.SteamLobbies).HostText);

        viewModel.SteamLobbyHostSearchText = "missing";
        viewModel.ActionSearchSteamLobbies();

        Assert.Empty(viewModel.SteamLobbies);
        Assert.Equal("Hosted Steam Servers (0 servers; 0 players)", viewModel.SteamLobbiesHeaderText);
        Assert.Equal("No hosted Steam lobbies match the current filters.", viewModel.SteamLobbyStatusText);

        viewModel.SteamLobbyHostSearchText = "  ";
        viewModel.ActionSearchSteamLobbies();

        Assert.Equal(2, viewModel.SteamLobbies.Count);
        Assert.Equal("Hosted Steam Servers (2 servers; 0 players)", viewModel.SteamLobbiesHeaderText);
        Assert.Equal(string.Empty, viewModel.SteamLobbyStatusText);
    }

    [Fact]
    public void SteamLobbyHeader_ShowsServerAndPlayerCountsAndRefreshClearsThem()
    {
        var browser = new TestSteamLobbyBrowser();
        using var messageBroker = new MessageBroker();
        using var viewModel = new CoopConnectMenuVM(browser, messageBroker);

        Assert.Equal("Hosted Steam Servers (0 servers; 0 players)", viewModel.SteamLobbiesHeaderText);

        SelectSteamLobbiesTab(viewModel);
        browser.Complete(
            CreateLobby(1, "Mountain King", connectedPlayers: 3),
            CreateLobby(2, "River Trader", connectedPlayers: 4));
        Assert.Equal("Hosted Steam Servers (2 servers; 7 players)", viewModel.SteamLobbiesHeaderText);

        viewModel.ActionRefreshSteamLobbies();

        Assert.Equal("Hosted Steam Servers (0 servers; 0 players)", viewModel.SteamLobbiesHeaderText);
    }

    [Fact]
    public void SteamLobbySearch_UsesClearHostNameLabelsAndPrompt()
    {
        var browser = new TestSteamLobbyBrowser();
        using var messageBroker = new MessageBroker();
        using var viewModel = new CoopConnectMenuVM(browser, messageBroker);

        Assert.Equal("Host Name", viewModel.HostSearchLabelText);
        Assert.Equal("Type a host name...", viewModel.HostSearchPlaceholderText);
        Assert.Equal("Host Name", viewModel.HostColumnText);
        Assert.Equal("Connected Players", viewModel.ConnectedPlayersColumnText);
        Assert.Equal("Password", viewModel.PasswordFilterLabelText);
        Assert.Equal("Minimum Players", viewModel.MinimumPlayersFilterLabelText);
        Assert.Equal("Any Password", viewModel.PasswordFilterButtonText);
        Assert.Equal(0, viewModel.MinimumSteamLobbyPlayers);
    }

    [Fact]
    public void SelectingSteamLobbiesTab_RequestsSearchFieldFocusOnce()
    {
        var browser = new TestSteamLobbyBrowser();
        using var messageBroker = new MessageBroker();
        using var viewModel = new CoopConnectMenuVM(browser, messageBroker);
        int activationCount = 0;
        viewModel.SteamLobbiesTabActivated += () => activationCount++;

        SelectSteamLobbiesTab(viewModel);
        viewModel.Tabs[1].ExecuteSelection();

        Assert.Equal(1, activationCount);
    }
    [Fact]
    public void SteamLobbyPasswordFilter_CyclesThroughAllModes()
    {
        var browser = new TestSteamLobbyBrowser();
        using var messageBroker = new MessageBroker();
        using var viewModel = new CoopConnectMenuVM(browser, messageBroker);
        
        SelectSteamLobbiesTab(viewModel);
        browser.Complete(
            CreateLobby(1, "Open Host", passwordRequired: false),
            CreateLobby(2, "Protected Host", passwordRequired: true));
        
        Assert.Equal(new[] {"Open Host", "Protected Host"}, VisibleHosts(viewModel));
        Assert.Equal("Any Password", viewModel.PasswordFilterButtonText);
        
        viewModel.ActionCycleSteamLobbyPasswordFilter();
        
        Assert.Equal("No password", viewModel.PasswordFilterButtonText);
        Assert.Equal("Open Host", Assert.Single(viewModel.SteamLobbies).HostText);
        
        viewModel.ActionCycleSteamLobbyPasswordFilter();
        
        Assert.Equal("Password required", viewModel.PasswordFilterButtonText);
        Assert.Equal("Protected Host", Assert.Single(viewModel.SteamLobbies).HostText);
        
        viewModel.ActionCycleSteamLobbyPasswordFilter();
        
        Assert.Equal("Any Password", viewModel.PasswordFilterButtonText);
        Assert.Equal(2, viewModel.SteamLobbies.Count);
    }
    [Fact]
    public void MinimumSteamLobbyPlayers_FiltersLobbiesAndClampsNegativeValues()
    {
        var browser = new TestSteamLobbyBrowser();
        using var messageBroker = new MessageBroker();
        using var viewModel = new CoopConnectMenuVM(browser, messageBroker);
        
        SelectSteamLobbiesTab(viewModel);
        browser.Complete(
            CreateLobby(1, "Solo Host", connectedPlayers: 1),
            CreateLobby(2, "Busy Host", connectedPlayers: 4),
            CreateLobby(3, "Full Host", connectedPlayers: 8));

        viewModel.MinimumSteamLobbyPlayers = 4;
        
        Assert.Equal(new[] {"Busy Host", "Full Host"}, VisibleHosts(viewModel));
        Assert.Equal("Hosted Steam Servers (2 servers; 12 players)", viewModel.SteamLobbiesHeaderText);
        
        viewModel.MinimumSteamLobbyPlayers = -1;
        
        Assert.Equal(0, viewModel.MinimumSteamLobbyPlayers);
        Assert.Equal(3, viewModel.SteamLobbies.Count);
    }
    [Fact]
    public void SteamLobbyFilters_CombineBeforePagination()
    {
        var browser = new TestSteamLobbyBrowser();
        using var messageBroker = new MessageBroker();
        using var viewModel = new CoopConnectMenuVM(browser, messageBroker);
        
        SelectSteamLobbiesTab(viewModel);
        browser.Complete(
            CreateLobby(1, "Alpha Open", connectedPlayers: 4),
            CreateLobby(2, "Alpha Protected", connectedPlayers: 5, passwordRequired: true),
            CreateLobby(3, "Other Open", connectedPlayers: 6),
            CreateLobby(4, "Alpha Small", connectedPlayers: 1));

        viewModel.SteamLobbyHostSearchText = "Alpha";
        viewModel.MinimumSteamLobbyPlayers = 3;
        viewModel.ActionCycleSteamLobbyPasswordFilter();
        
        Assert.Equal("Alpha Open", Assert.Single(viewModel.SteamLobbies).HostText);
        Assert.Equal("Hosted Steam Servers (1 servers; 4 players)", viewModel.SteamLobbiesHeaderText);
    }

    private static void SelectSteamLobbiesTab(CoopConnectMenuVM viewModel)
    {
        Assert.Equal(CoopConnectMenuVM.SteamLobbiesTabId, viewModel.Tabs[1].Id);
        viewModel.Tabs[1].ExecuteSelection();
    }

    private static SteamLobbySummary CreateLobby(ulong lobbyId, string ownerName, int connectedPlayers = 0, bool passwordRequired = false)
    {
        return new SteamLobbySummary
        {
            LobbyId = lobbyId,
            OwnerName = ownerName,
            ConnectedPlayers = connectedPlayers,
            PasswordRequired = passwordRequired,
            ProtocolVersion = SessionJoinInfo.CurrentVersion,
            ModVersion = ModInformation.BuildVersion,
        };
    }

    private static string[] VisibleHosts(CoopConnectMenuVM viewModel)
    {
        return viewModel.SteamLobbies.Select(lobby => lobby.HostText).ToArray();
    }

    private sealed class TestCoopOptionsStore : ICoopOptionsStore
    {
        private CoopOptionsData options;

        public TestCoopOptionsStore(CoopOptionsData? options = null)
        {
            this.options = options ?? new CoopOptionsData();
        }

        public string FilePath => string.Empty;

        public bool TryLoad(out CoopOptionsData loaded)
        {
            loaded = options;
            return true;
        }

        public CoopOptionsData LoadOrDefault() => options;

        public void Save(CoopOptionsData saved)
        {
            options = saved;
        }
    }

    private sealed class TestSteamLobbyBrowser : ISteamLobbyBrowser
    {
        private Action<IReadOnlyList<SteamLobbySummary>, string>? onCompleted;
        private Action<IReadOnlyList<SteamLobbySummary>>? onProgress;

        public int RequestCount { get; private set; }

        public void RequestLobbies(
            Action<IReadOnlyList<SteamLobbySummary>, string> callback,
            Action<IReadOnlyList<SteamLobbySummary>>? progress = null)
        {
            RequestCount++;
            onCompleted = callback;
            onProgress = progress;
        }

        public void Progress(params SteamLobbySummary[] lobbies)
        {
            Assert.NotNull(onProgress);
            onProgress!(lobbies);
        }

        public void Complete(params SteamLobbySummary[] lobbies)
        {
            Assert.NotNull(onCompleted);
            onCompleted!(lobbies, string.Empty);
        }

        public void Fail(string error)
        {
            Assert.NotNull(onCompleted);
            onCompleted!(Array.Empty<SteamLobbySummary>(), error);
        }
    }
}
