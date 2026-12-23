using GameInterface.Services.UI.CoopOptions.Providers.UITab;
using Common.Messaging;
using Coop.Api.Messaging;
using GameInterface.Configuration;
using GameInterface.Services.CampaignService.Messages;
using GameInterface.Services.UI.CoopOptions;
using GameInterface.Services.UI.CoopOptions.Providers;
using GameInterface.Services.UI.CoopOptions.Providers.KillFeedTab;
using GameInterface.Services.UI.CoopOptions.Providers.PlayerNameplatesTab;
using GameInterface.Services.UI.CoopOptions.Providers.PlayerNameplatesTab.Sections;
using GameInterface.Services.UI.Messages;
using GameInterface.Services.UI.PlayerNameplates;
using System;
using System.IO;
using System.Xml.Linq;
using Xunit;

namespace GameInterface.Tests.Services.UI;

/// <summary>Verifies the client and server nameplate option gates.</summary>
[Collection("ModConfigSerial")]
public class PlayerNameplatesOptionsTests
{
    [Fact]
    public void PlayerNameplates_DefaultToAlways()
    {
        using var messageBroker = new MessageBroker();
        var provider = new PlayerNameplatesOptionsTabProvider();

        var tab = provider.CreateTab(new CoopOptionsData(), messageBroker, _ => { });

        var section = Assert.IsType<PlayerNameplatesSection>(Assert.Single(tab.Sections));
        Assert.Equal(PlayerNameplatesDisplayMode.Always, section.SelectedDisplayMode);
    }

    [Theory]
    [InlineData(PlayerNameplatesDisplayMode.Always)]
    [InlineData(PlayerNameplatesDisplayMode.HoldIndicators)]
    [InlineData(PlayerNameplatesDisplayMode.Never)]
    public void PlayerNameplates_Mode_PersistAndPublishAfterApply(PlayerNameplatesDisplayMode mode)
    {
        string filePath = CreateTempFilePath();

        try
        {
            var store = new CoopOptionsStore(filePath);
            using var messageBroker = new MessageBroker();
            PlayerNameplateVisibilitySelected? selected = null;
            Action<MessagePayload<PlayerNameplateVisibilitySelected>> handler = payload => selected = payload.What;
            messageBroker.Subscribe(handler);
            var provider = new PlayerNameplatesOptionsTabProvider();
            var tab = provider.CreateTab(store.LoadOrDefault(), messageBroker, _ => { });
            var section = Assert.IsType<PlayerNameplatesSection>(Assert.Single(tab.Sections));

            section.DisplayModeSelector.SelectedIndex = (int)mode;
            var options = store.LoadOrDefault();
            tab.Apply(options);
            store.Save(options);
            tab.AfterApply();

            Assert.Equal(mode, PlayerNameplatesOptionsTabProvider.GetDisplayModeOrDefault(store.LoadOrDefault()));
            Assert.True(selected.HasValue);
            Assert.Equal(mode, selected.Value.DisplayMode);
            GC.KeepAlive(handler);
        }
        finally
        {
            if (File.Exists(filePath)) File.Delete(filePath);
        }
    }

    [Theory]
    [InlineData(true, PlayerNameplatesDisplayMode.Always)]
    [InlineData(false, PlayerNameplatesDisplayMode.Never)]
    public void PlayerNameplates_LegacyBool_MapsToDisplayMode(bool legacyValue, PlayerNameplatesDisplayMode expected)
    {
        string filePath = CreateTempFilePath();

        try
        {
            File.WriteAllText(
                filePath,
                "{\""
                    + PlayerNameplatesOptionsTabProvider.TabId
                    + "\":{\""
                    + PlayerNameplatesSection.SectionId
                    + "\":{\"showPlayerNameplates\":"
                    + (legacyValue ? "true" : "false")
                    + "}}}");

            var store = new CoopOptionsStore(filePath);

            Assert.Equal(expected, PlayerNameplatesOptionsTabProvider.GetDisplayModeOrDefault(store.LoadOrDefault()));
        }
        finally
        {
            if (File.Exists(filePath)) File.Delete(filePath);
        }
    }

    [Theory]
    [InlineData("\"Always\"", PlayerNameplatesDisplayMode.Always)]
    [InlineData("\"HoldIndicators\"", PlayerNameplatesDisplayMode.HoldIndicators)]
    [InlineData("\"Never\"", PlayerNameplatesDisplayMode.Never)]
    public void PlayerNameplates_DisplayMode_RoundTripsUnderLegacyKey(string jsonValue, PlayerNameplatesDisplayMode expected)
    {
        string filePath = CreateTempFilePath();

        try
        {
            File.WriteAllText(
                filePath,
                "{\""
                    + PlayerNameplatesOptionsTabProvider.TabId
                    + "\":{\""
                    + PlayerNameplatesSection.SectionId
                    + "\":{\"showPlayerNameplates\":"
                    + jsonValue
                    + "}}}");

            var store = new CoopOptionsStore(filePath);

            Assert.Equal(expected, PlayerNameplatesOptionsTabProvider.GetDisplayModeOrDefault(store.LoadOrDefault()));
        }
        finally
        {
            if (File.Exists(filePath)) File.Delete(filePath);
        }
    }

    [Fact]
    public void PlayerNameplates_Apply_PersistsUnderLegacyKey()
    {
        string filePath = CreateTempFilePath();

        try
        {
            var store = new CoopOptionsStore(filePath);
            using var messageBroker = new MessageBroker();
            var provider = new PlayerNameplatesOptionsTabProvider();
            var tab = provider.CreateTab(store.LoadOrDefault(), messageBroker, _ => { });
            var section = Assert.IsType<PlayerNameplatesSection>(Assert.Single(tab.Sections));

            section.DisplayModeSelector.SelectedIndex = (int)PlayerNameplatesDisplayMode.HoldIndicators;
            var options = store.LoadOrDefault();
            tab.Apply(options);
            store.Save(options);

            string saved = File.ReadAllText(filePath);
            Assert.Contains("\"showPlayerNameplates\"", saved);
            Assert.DoesNotContain("playerNameplatesDisplayMode", saved);
            Assert.Equal(
                PlayerNameplatesDisplayMode.HoldIndicators,
                PlayerNameplatesOptionsTabProvider.GetDisplayModeOrDefault(store.LoadOrDefault()));
        }
        finally
        {
            if (File.Exists(filePath)) File.Delete(filePath);
        }
    }

    [Fact]
    public void ServerDisabled_HidesPlayerNameplatesSettings()
    {
        string filePath = CreateTempFilePath();

        try
        {
            using var messageBroker = new MessageBroker();
            var viewModel = CreateViewModel(filePath, messageBroker, false);

            Assert.False(Assert.IsType<UISection>(Assert.Single(viewModel.UITab.Sections)).NameplatesAvailable);
            Assert.DoesNotContain(viewModel.Tabs, tab => tab.Id == PlayerNameplatesOptionsTabProvider.TabId);
            viewModel.OnFinalize();
        }
        finally
        {
            if (File.Exists(filePath)) File.Delete(filePath);
        }
    }

    [Fact]
    public void ServerDisabledAfterMenuOpened_HidesPlayerNameplatesSettings()
    {
        string filePath = CreateTempFilePath();

        try
        {
            using var messageBroker = new MessageBroker();
            var viewModel = CreateViewModel(filePath, messageBroker, true);
            Assert.True(Assert.IsType<UISection>(Assert.Single(viewModel.UITab.Sections)).NameplatesAvailable);

            messageBroker.Publish(
                this,
                new ModConfigApplied(new ModOptions(new ModOptionsData { ShowPlayerNameplates = false })));

            Assert.False(Assert.IsType<UISection>(Assert.Single(viewModel.UITab.Sections)).NameplatesAvailable);
            Assert.DoesNotContain(viewModel.Tabs, tab => tab.Id == PlayerNameplatesOptionsTabProvider.TabId);
            Assert.Equal(UIOptionsTabProvider.TabId, viewModel.SelectedTab.Id);
            viewModel.OnFinalize();
        }
        finally
        {
            if (File.Exists(filePath)) File.Delete(filePath);
        }
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    public void AlliedTeam_UsesMissionTeamRelationship(
        bool isPlayerTeam,
        bool isEnemyOfPlayerTeam,
        bool expected)
    {
        Assert.Equal(
            expected,
            new PlayerNameplateEligibility().IsAlliedTeam(
                isPlayerTeam,
                isEnemyOfPlayerTeam,
                false,
                false,
                false));
    }

    [Fact]
    public void InvalidTournamentSpectatorTeams_AreAllied()
    {
        Assert.True(new PlayerNameplateEligibility().IsAlliedTeam(false, false, true, false, true));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void MixedTeamValidity_IsAlliedOnlyInTournaments(bool isTournament, bool expected)
    {
        Assert.Equal(
            expected,
            new PlayerNameplateEligibility().IsAlliedTeam(false, false, false, true, isTournament));
    }

    [Fact]
    public void PlayerNameplatesMovie_ReferencesNestedMarkerWidgetsByPath()
    {
        var document = XDocument.Load(PopupUIMovieBindingTests.FindMoviePath("PlayerNameplates.xml"));
        var marker = Assert.Single(document.Descendants("NameMarkerListPanel"));

        Assert.Equal(@"NameContainer\NameText", marker.Attribute("NameTextWidget")?.Value);
        Assert.Equal(@"NameContainer\TypeVisual", marker.Attribute("TypeVisualWidget")?.Value);

        var container = Assert.Single(marker.Descendants(),
            element => element.Attribute("Id")?.Value == "NameContainer");
        Assert.Single(container.Descendants(), element => element.Attribute("Id")?.Value == "NameText");
        Assert.Single(container.Descendants(), element => element.Attribute("Id")?.Value == "TypeVisual");
    }

    private static string CreateTempFilePath()
    {
        return Path.Combine(Path.GetTempPath(), $"bannerlord-coop-nameplate-options-{Guid.NewGuid():N}.json");
    }

    private static CoopOptionsVM CreateViewModel(
        string filePath,
        IMessageBroker messageBroker,
        bool serverAllowsNameplates)
    {
        ICoopOptionsTabProvider[] providers =
        {
            new UIOptionsTabProvider()
        };
        var modOptions = new ModOptions(new ModOptionsData
        {
            ShowPlayerNameplates = serverAllowsNameplates
        });
        return new CoopOptionsVM(
            new CoopOptionsStore(filePath),
            messageBroker,
            providers,
            modOptions,
            () => { });
    }
}
