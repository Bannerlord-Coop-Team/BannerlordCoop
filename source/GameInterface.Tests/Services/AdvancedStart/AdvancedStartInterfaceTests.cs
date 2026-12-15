using Common.Tests.Utils;
using Common.Util;
using GameInterface.Configuration;
using GameInterface.Services.AdvancedStart;
using GameInterface.Services.AdvancedStart.Data;
using GameInterface.Services.AdvancedStart.Interfaces;
using GameInterface.Services.AdvancedStart.Messages;
using GameInterface.Tests.Services.SiegeEvents;
using Moq;
using SandBox.AdvancedStartOptions;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.Core;
using TaleWorlds.Library;
using Xunit;

namespace GameInterface.Tests.Services.AdvancedStart;

[Collection(nameof(CampaignCurrentCollection))]
public class AdvancedStartInterfaceTests : IDisposable
{
    private readonly ShippedGameTexts texts = new ShippedGameTexts();
    private readonly Campaign previousCampaign = Campaign.Current;

    public void Dispose()
    {
        Campaign.Current = previousCampaign;
        texts.Dispose();
    }

    [Theory]
    // Every vanilla start offered, four of which change the world.
    [InlineData(null, false, true)]
    // The host turned the window off.
    [InlineData(false, false, false)]
    // Only outlaw and beggar left, neither of which changes the world.
    [InlineData(null, true, false)]
    public void OffersWorldStarts_FollowsTheConfig(bool? enabled, bool onlyLocalStarts, bool expected)
    {
        var config = new AdvancedStartConfigData
        {
            Enabled = enabled,
            StartTypes = onlyLocalStarts
                ? new AdvancedStartTypesConfigData { Trader = false, Mercenary = false, Vassal = false, King = false }
                : null,
        };

        Assert.Equal(expected, AdvancedStartInterface.OffersWorldStarts(VanillaAdvancedStartType.All, config));
    }

    [Fact]
    public void CreatePolicy_ClockMovesWhilePlayersPick_AnnouncesTheChangeOnce()
    {
        SetCampaignClock(moved: false);
        var campaign = Campaign.Current;
        campaign.CampaignEvents = new CampaignEvents();
        var modConfig = new Mock<IModConfig>();
        modConfig.Setup(config => config.Data).Returns(new ModConfigData());
        var broker = new TestMessageBroker();
        var advancedStart = new AdvancedStartInterface(modConfig.Object, broker, null, null,
            Array.Empty<IAdvancedStartType>(), Array.Empty<IAdvancedStartModifier>());

        // Two players joining before anyone resumes.
        Assert.False(advancedStart.CreatePolicy().WorldStarted);
        advancedStart.CreatePolicy();
        campaign.CampaignEvents.Tick(0.1f);
        Assert.Empty(broker.Messages);

        campaign._gameModels = CreateClockModels(moved: true);
        campaign.CampaignEvents.Tick(0.1f);
        campaign.CampaignEvents.Tick(0.1f);

        Assert.IsType<AdvancedStartPolicyChanged>(Assert.Single(broker.Messages));
        Assert.True(advancedStart.CreatePolicy().WorldStarted);
    }

    [Fact]
    public void RunAfterFirstResumeConfirmed_WaitAsksAgain_StartRunsOnceAndStopsAsking()
    {
        SetCampaignClock(moved: false);
        var advancedStart = CreateInterface();
        advancedStart.UpdateWorldStartsOffered(true);
        int starts = 0;

        var shown = CaptureResumePopups(popups =>
        {
            advancedStart.RunAfterFirstResumeConfirmed(() => starts++);
            popups[0].NegativeAction?.Invoke();
            Assert.Equal(0, starts);

            advancedStart.RunAfterFirstResumeConfirmed(() => starts++);
            popups[1].AffirmativeAction();
            Assert.Equal(1, starts);

            // Confirmed, so the next resume goes straight through even though the clock hasn't moved yet.
            advancedStart.RunAfterFirstResumeConfirmed(() => starts++);
        });

        Assert.Equal(2, starts);
        Assert.Equal(2, shown.Count);
        Assert.Equal(("Start", "Wait"), (shown[0].AffirmativeText, shown[0].NegativeText));
    }

    [Theory]
    // The host offers no start that the resume would lock.
    [InlineData(false, false)]
    // Someone already resumed the campaign, so the world starts are locked anyway.
    [InlineData(true, true)]
    public void RunAfterFirstResumeConfirmed_NothingLeftToLock_RunsWithoutAsking(bool worldStartsOffered, bool clockMoved)
    {
        SetCampaignClock(clockMoved);
        var advancedStart = CreateInterface();
        advancedStart.UpdateWorldStartsOffered(worldStartsOffered);
        int starts = 0;

        var shown = CaptureResumePopups(_ => advancedStart.RunAfterFirstResumeConfirmed(() => starts++));

        Assert.Equal(1, starts);
        Assert.Empty(shown);
    }

    [Fact]
    public void BuildOptions_ShowsOfferedModifiersOnly_AndTheirPicksReachTheServer()
    {
        var modifiers = new[]
        {
            // Shown as vanilla's own option.
            new FakeModifier("PersonalShip", limit: 1),
            // Brings its own option.
            new FakeModifier("CoopSiblings", limit: 3, max => new IntAdvancedStartOption("CoopSiblings", "start", 0, max, null)),
            new FakeModifier("SwitchedOff", limit: 0),
        };
        var advancedStart = CreateInterface(modifiers);
        var startTypes = VanillaAdvancedStartType.All;
        var policy = AdvancedStartInterface.CreatePolicy(startTypes, modifiers, null,
            false, Array.Empty<string>(), new[] { "vlandia" });

        var options = advancedStart.BuildOptions(CreateOptions(
            CreateList("StartType", "default", "default", "vassal"),
            CreateList("KingdomId", "", "vlandia"),
            new BooleanAdvancedStartOption("PersonalShip", "start", null),
            new BooleanAdvancedStartOption("SwitchedOff", "start", null),
            new BooleanAdvancedStartOption("WorldScenario", "world", null)), policy);

        Assert.Equal(new[] { "StartType", "KingdomId", "PersonalShip", "CoopSiblings" },
            options.GetAllOptions().Select(option => option.StringId));

        options.GetOption("StartType").SetValue("vassal");
        options.GetOption("PersonalShip").SetValue(true);
        options.GetOption("CoopSiblings").SetValue(2);
        var pick = AdvancedStartInterface.PickStart(policy, startTypes, modifiers, AdvancedStartInterface.ToSelections(options));

        Assert.Equal("vassal", pick.StartType.Id);
        Assert.Equal("vlandia", pick.KingdomId);
        Assert.Equal(new[] { ("PersonalShip", 1), ("CoopSiblings", 2) },
            pick.Modifiers.Select(modifier => (modifier.Modifier.OptionId, modifier.Value)));
    }

    [Fact]
    public void BuildOptions_VanillaHasNoStartTypeList_ReturnsNull()
    {
        var policy = CreateVanillaPolicy(new[] { "default", "outlaw" }, false, Array.Empty<string>(), new[] { "vlandia" });

        Assert.Null(CreateInterface().BuildOptions(CreateOptions(CreateList("KingdomId", "", "vlandia")), policy));
    }

    [Fact]
    public void ClassifyKingdoms_ListsEachIdByTheKingdomItResolvesTo()
    {
        var playerClan = ObjectHelper.SkipConstructor<Clan>();
        Kingdom CreateKingdom(Clan ruler, bool eliminated = false)
        {
            var kingdom = ObjectHelper.SkipConstructor<Kingdom>();
            kingdom._rulingClan = ruler;
            kingdom._isEliminated = eliminated;
            return kingdom;
        }
        // Two imperial ids resolve to the one empire a player rules.
        var unitedEmpire = CreateKingdom(playerClan);

        var (joinable, playerRuled) = AdvancedStartInterface.ClassifyKingdoms(new[]
        {
            ("vlandia", CreateKingdom(ObjectHelper.SkipConstructor<Clan>())),
            ("sturgia", CreateKingdom(null)),
            ("aserai", CreateKingdom(playerClan, eliminated: true)),
            ("khuzait", null),
            ("empire", unitedEmpire),
            ("empire_s", unitedEmpire),
        }, clan => clan == playerClan);

        Assert.Equal(new[] { "vlandia", "sturgia", "empire", "empire_s" }, joinable);
        Assert.Equal(new[] { "empire", "empire_s" }, playerRuled);
    }

    [Fact]
    public void CopyKingdomOption_LocksReadTheLatestPolicy_AndOpenOnTheFirstKingdom()
    {
        var advancedStart = CreateInterface();
        var joinable = new[] { "vlandia", "sturgia" };
        var opened = CreateVanillaPolicy(new[] { "default", "king" }, false, Array.Empty<string>(), joinable);
        advancedStart.UpdateServerPolicy(opened);
        var kingdoms = advancedStart.CopyKingdomOption(CreateList("KingdomId", "", "vlandia", "sturgia"), opened);
        var options = CreateOptions(CreateList("StartType", "king", "king"), kingdoms);

        bool lockedWhenOpened = kingdoms.GetItemCondition("vlandia", options, out _);
        // Another player becomes Vlandia's ruler while the window is open.
        advancedStart.UpdateServerPolicy(CreateVanillaPolicy(new[] { "default", "king" }, false, new[] { "vlandia" }, joinable));

        Assert.False(lockedWhenOpened);
        Assert.True(kingdoms.GetItemCondition("vlandia", options, out var reason));
        Assert.Equal("Another player already rules this kingdom.", reason.ToString());
        Assert.False(kingdoms.GetItemCondition("sturgia", options, out _));
        Assert.Equal("vlandia", kingdoms.GetDefaultValue<string>());
    }

    [Fact]
    public void CopyStartTypeOption_DefaultSwitchedOff_StaysListedButLocked_AndOtherSwitchedOffStartsAreDropped()
    {
        var advancedStart = CreateInterface();
        var policy = CreateVanillaPolicy(new[] { "outlaw" }, false, Array.Empty<string>(), new[] { "vlandia" });
        advancedStart.UpdateServerPolicy(policy);
        var startTypes = advancedStart.CopyStartTypeOption(
            CreateList("StartType", "default", "default", "outlaw", "beggar"), policy);
        var options = CreateOptions(startTypes);

        Assert.True(startTypes.GetItemCondition("default", options, out var reason));
        Assert.Equal("The host only offers this start when no other start can be picked.", reason.ToString());
        Assert.False(startTypes.GetItemCondition("outlaw", options, out _));
        Assert.Equal(new[] { "default", "outlaw" }, startTypes.GetItems().Select(item => item.Identifier));
        Assert.Equal("outlaw", startTypes.GetDefaultValue<string>());
    }

    [Fact]
    public void OffersPickableStart_OnlyAModifier_IsTrue()
    {
        // The default start with a ship on top is still a pick worth opening the window for.
        var policy = AdvancedStartInterface.CreatePolicy(Array.Empty<IAdvancedStartType>(),
            new[] { new FakeModifier("PersonalShip", limit: 1) }, null, false, Array.Empty<string>(), new[] { "vlandia" });

        Assert.True(AdvancedStartInterface.OffersPickableStart(policy));
    }

    [Theory]
    // Outlaw doesn't change the world, so it stays pickable after the clock moves.
    [InlineData(new[] { "default", "outlaw" }, true, new string[0], new[] { "vlandia" }, true)]
    // Only world starts are offered and the clock has moved.
    [InlineData(new[] { "default", "trader", "mercenary", "vassal", "king" }, true, new string[0], new[] { "vlandia" }, false)]
    // A king start with every joinable kingdom already ruled by a player.
    [InlineData(new[] { "default", "king" }, false, new[] { "vlandia" }, new[] { "vlandia" }, false)]
    // A vassal start can still join a kingdom a player rules.
    [InlineData(new[] { "default", "vassal" }, false, new[] { "vlandia" }, new[] { "vlandia" }, true)]
    // A kingdom start in a world with no joinable kingdoms.
    [InlineData(new[] { "default", "mercenary" }, false, new string[0], new string[0], false)]
    public void OffersPickableStart_FollowsWorldAndKingdomLocks(
        string[] startTypes, bool worldStarted, string[] playerRuled, string[] joinable, bool expected)
    {
        var policy = CreateVanillaPolicy(startTypes, worldStarted, playerRuled, joinable);

        Assert.Equal(expected, AdvancedStartInterface.OffersPickableStart(policy));
    }

    [Theory]
    // A king start with no joinable kingdom.
    [InlineData(new[] { "default", "king" }, new[] { "king" }, false, false)]
    // A host offering only outlaw sends every start type trait array empty.
    [InlineData(new[] { "default", "outlaw" }, null, true, true)]
    public void WillShowStartOptions_NullArraysFromTheWire_CountAsEmpty(
        string[] startTypes, string[] traitStartTypes, bool worldStarted, bool expected)
    {
        var advancedStart = CreateInterface();

        advancedStart.UpdateServerPolicy(new AdvancedStartPolicy(startTypes,
            worldStartTypes: traitStartTypes,
            kingdomStartTypes: traitStartTypes,
            modifierLimits: null,
            worldStarted: worldStarted,
            playerRuledKingdomIds: null,
            joinableKingdomIds: null));

        Assert.Equal(expected, advancedStart.WillShowStartOptions());
    }

    [Theory]
    [InlineData("default")]
    [InlineData("outlaw")]
    // The policy doesn't list it, so the hero keeps the default start.
    [InlineData("king")]
    public void PickStart_AppliesATickedModifierWhateverTheStart(string startTypeId)
    {
        var ship = new FakeModifier("PersonalShip", limit: 1);
        var offered = VanillaAdvancedStartType.All.Where(startType => startType.Id == "outlaw");
        var policy = AdvancedStartInterface.CreatePolicy(offered, new[] { ship }, null,
            false, Array.Empty<string>(), new[] { "vlandia" });

        var pick = AdvancedStartInterface.PickStart(policy, VanillaAdvancedStartType.All, new[] { ship }, new[]
        {
            new AdvancedStartSelection("StartType", startTypeId),
            new AdvancedStartSelection("KingdomId", "vlandia"),
            new AdvancedStartSelection("PersonalShip", "True"),
        });

        Assert.Equal(new[] { ((IAdvancedStartModifier)ship, 1) }, pick.Modifiers);
    }

    [Theory]
    // The client sends an unticked modifier as "False".
    [InlineData("False", 1)]
    // The host doesn't offer it.
    [InlineData("True", 0)]
    public void PickStart_SkipsAModifierThatIsUntickedOrNotOffered(string pickedValue, int limit)
    {
        var ship = new FakeModifier("PersonalShip", limit);
        var policy = AdvancedStartInterface.CreatePolicy(VanillaAdvancedStartType.All, new[] { ship }, null,
            false, Array.Empty<string>(), new[] { "vlandia" });

        var pick = AdvancedStartInterface.PickStart(policy, VanillaAdvancedStartType.All, new[] { ship },
            new[] { new AdvancedStartSelection("PersonalShip", pickedValue) });

        Assert.Empty(pick.Modifiers);
    }

    [Theory]
    // A king start for a kingdom no one rules still applies.
    [InlineData("king", "sturgia", false, true, true)]
    // Another player took the picked kingdom after the window opened, though a free one is left.
    [InlineData("king", "vlandia", false, true, false)]
    // The picked kingdom can't be joined.
    [InlineData("vassal", "aserai", false, true, false)]
    // The clock moved after the window opened.
    [InlineData("trader", null, true, true, false)]
    // The host no longer offers the picked start.
    [InlineData("king", "sturgia", false, false, false)]
    public void PickStart_AppliesOnlyStartsThePolicyStillAllows(string startTypeId, string kingdomId,
        bool worldStarted, bool kingOffered, bool expectApplies)
    {
        string[] offered = kingOffered ? new[] { "default", "trader", "vassal", "king" } : new[] { "default", "outlaw" };
        var policy = CreateVanillaPolicy(offered, worldStarted,
            playerRuled: new[] { "vlandia" }, joinable: new[] { "vlandia", "sturgia" });
        var selections = new[]
        {
            new AdvancedStartSelection("StartType", startTypeId),
            new AdvancedStartSelection("KingdomId", kingdomId),
        };

        var pick = AdvancedStartInterface.PickStart(policy, VanillaAdvancedStartType.All,
            Array.Empty<IAdvancedStartModifier>(), selections);

        Assert.Equal(expectApplies ? startTypeId : null, pick.StartType?.Id);
        Assert.Equal(expectApplies, pick.StartApplies);
    }

    [Theory]
    // The default start card sends no selections, which arrive as null.
    [InlineData(null, false)]
    [InlineData("default", false)]
    // Switched off, the default start is still offered once no other start can be picked.
    [InlineData("default", true)]
    public void PickStart_DefaultStartSwitchedOff_AppliesOnlyAsTheFallback(string startTypeId, bool worldStarted)
    {
        var policy = CreateVanillaPolicy(new[] { "king" }, worldStarted, Array.Empty<string>(), new[] { "vlandia" });
        var selections = startTypeId == null ? null : new[] { new AdvancedStartSelection("StartType", startTypeId) };

        var pick = AdvancedStartInterface.PickStart(policy, VanillaAdvancedStartType.All,
            Array.Empty<IAdvancedStartModifier>(), selections);

        Assert.Null(pick.StartType);
        Assert.Equal(worldStarted, pick.StartApplies);
    }

    [Theory]
    [InlineData("2", 2)]
    // A number above the host's limit is capped at the limit.
    [InlineData("5", 3)]
    [InlineData("0", 0)]
    public void PickStart_CapsANumberAtTheHostsLimit(string pickedValue, int expected)
    {
        var siblings = new FakeModifier("CoopSiblings", limit: 3);
        var policy = AdvancedStartInterface.CreatePolicy(Array.Empty<IAdvancedStartType>(), new[] { siblings }, null,
            false, Array.Empty<string>(), new[] { "vlandia" });

        var expectedModifiers = expected == 0
            ? Array.Empty<(IAdvancedStartModifier, int)>()
            : new[] { ((IAdvancedStartModifier)siblings, expected) };

        var pick = AdvancedStartInterface.PickStart(policy, Array.Empty<IAdvancedStartType>(), new[] { siblings },
            new[] { new AdvancedStartSelection("CoopSiblings", pickedValue) });

        Assert.Equal(expectedModifiers, pick.Modifiers);
    }

    [Theory]
    // Beggar can always be picked, so the default start stays locked.
    [InlineData(new[] { "beggar" }, false, new string[0], new[] { "beggar" }, "beggar")]
    // The only other start locked when the clock moved, so the default start is the fallback.
    [InlineData(new[] { "king" }, true, new string[0], new[] { "default", "king" }, "default")]
    // Every kingdom a king start could take is ruled by a player.
    [InlineData(new[] { "king" }, false, new[] { "vlandia" }, new[] { "default", "king" }, "default")]
    // The window opens on the first start that can be picked.
    [InlineData(new[] { "outlaw", "king" }, true, new string[0], new[] { "outlaw", "king" }, "outlaw")]
    public void CreatePolicy_DefaultStartSwitchedOff_IsOnlyTheFallback(string[] startTypes, bool worldStarted,
        string[] playerRuled, string[] expectedStartTypes, string expectedOpensOn)
    {
        var policy = CreateVanillaPolicy(startTypes, worldStarted, playerRuled, new[] { "vlandia" });

        Assert.Equal(expectedStartTypes, policy.StartTypes);
        Assert.Equal(expectedOpensOn, AdvancedStartInterface.GetOpeningStartType(policy));
        bool defaultOffered = expectedStartTypes.Contains("default");
        Assert.Equal(defaultOffered ? null : AdvancedStartInterface.DefaultStartOffLockId,
            AdvancedStartInterface.GetStartTypeLockId(policy, "default", new[] { "vlandia" }));
    }

    [Fact]
    public void CreatePolicy_DefaultStartSwitchedOff_AModifierIsNoStartToPick()
    {
        var policy = AdvancedStartInterface.CreatePolicy(VanillaAdvancedStartType.All.Where(startType => startType.Id == "king"),
            new[] { new FakeModifier("PersonalShip", limit: 1) },
            new AdvancedStartConfigData { StartTypes = new AdvancedStartTypesConfigData { Default = false } },
            true, Array.Empty<string>(), new[] { "vlandia" });

        Assert.Equal(new[] { "default", "king" }, policy.StartTypes);
    }

    // The policy the server builds when it offers these start types, with the default start switched off when it isn't listed.
    private static AdvancedStartPolicy CreateVanillaPolicy(string[] startTypes, bool worldStarted,
        string[] playerRuled, string[] joinable) =>
        AdvancedStartInterface.CreatePolicy(VanillaAdvancedStartType.All.Where(startType => startTypes.Contains(startType.Id)),
            Array.Empty<IAdvancedStartModifier>(),
            new AdvancedStartConfigData
            {
                StartTypes = new AdvancedStartTypesConfigData { Default = startTypes.Contains("default") ? null : false },
            },
            worldStarted, playerRuled, joinable);

    private static AdvancedStartInterface CreateInterface(params IAdvancedStartModifier[] modifiers) =>
        new AdvancedStartInterface(null, null, null, null, Array.Empty<IAdvancedStartType>(), modifiers);

    private static SandBox.AdvancedStartOptions.AdvancedStartOptions CreateOptions(params AdvancedStartOption[] options)
    {
        var result = new SandBox.AdvancedStartOptions.AdvancedStartOptions();
        foreach (var option in options)
            result.Add(option);
        return result;
    }

    private static ListAdvancedStartOption CreateList(string id, string defaultValue, params string[] items) =>
        new ListAdvancedStartOption(id, "start",
            items.Select(item => (item, (ListAdvancedStartOption.ListItemCondition)null)).ToArray(), null, defaultValue);

    private static void SetCampaignClock(bool moved)
    {
        var campaign = ObjectHelper.SkipConstructor<Campaign>();
        campaign.GameMode = CampaignGameMode.Campaign;
        Campaign.Current = campaign;
        campaign.MapTimeTracker = new MapTimeTracker(CampaignTime.Zero);
        campaign._gameModels = CreateClockModels(moved);
    }

    // The test bootstrap pins the clock to zero, so a moved clock is a campaign that started before zero.
    private static GameModels CreateClockModels(bool moved) => new GameModels(new GameModel[]
    {
        new FakeTimeModel(moved ? new CampaignTime(-1) : CampaignTime.Zero),
    });

    // The event is static, so popups other tests show are left out.
    private static List<InquiryData> CaptureResumePopups(Action<List<InquiryData>> act)
    {
        var shown = new List<InquiryData>();
        Action<InquiryData, bool, bool> capture = (inquiry, _, _) =>
        {
            if (inquiry.TitleText == "Start the campaign?") shown.Add(inquiry);
        };
        // Through reflection, since the publicized event's backing field makes the plain name ambiguous.
        EventInfo showInquiry = typeof(InformationManager).GetEvent("OnShowInquiry", BindingFlags.Public | BindingFlags.Static);

        showInquiry.AddEventHandler(null, capture);
        try
        {
            act(shown);
        }
        finally
        {
            showInquiry.RemoveEventHandler(null, capture);
        }
        return shown;
    }

    private sealed class FakeTimeModel : DefaultCampaignTimeModel
    {
        public FakeTimeModel(CampaignTime startTime)
        {
            CampaignStartTime = startTime;
        }

        public override CampaignTime CampaignStartTime { get; }
    }

    private sealed class FakeModifier : IAdvancedStartModifier
    {
        private readonly int limit;
        private readonly Func<int, AdvancedStartOption> createOption;

        public FakeModifier(string optionId, int limit, Func<int, AdvancedStartOption> createOption = null)
        {
            OptionId = optionId;
            this.limit = limit;
            this.createOption = createOption;
        }

        public string OptionId { get; }
        public int GetLimit(AdvancedStartConfigData config) => limit;
        public AdvancedStartOption CreateOption(int limit) => createOption?.Invoke(limit);
        public void Run(Hero hero, int value) => throw new NotSupportedException();
    }
}
