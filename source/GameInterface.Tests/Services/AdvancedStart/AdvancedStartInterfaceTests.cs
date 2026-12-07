using GameInterface.Configuration;
using GameInterface.Services.AdvancedStart;
using GameInterface.Services.AdvancedStart.Data;
using GameInterface.Services.AdvancedStart.Interfaces;
using SandBox.AdvancedStartOptions;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Library;
using Xunit;

namespace GameInterface.Tests.Services.AdvancedStart;

public class AdvancedStartInterfaceTests : IDisposable
{
    private readonly GameTextManager previousTexts = GameTexts._gameTextManager;

    // Popups, labels and lock reasons read the shipped strings.
    public AdvancedStartInterfaceTests()
    {
        GameTexts._gameTextManager = new GameTextManager();
        var strings = new XmlDocument();
        strings.Load(Path.Combine(AppContext.BaseDirectory, "global_strings.xml"));
        GameTexts._gameTextManager.LoadFromXML(strings);
    }

    public void Dispose()
    {
        GameTexts._gameTextManager = previousTexts;
    }

    [Fact]
    public void CreatePolicy_OffersDefaultFirst_AndListsEachStartTypeTrait()
    {
        var policy = AdvancedStartInterface.CreatePolicy(VanillaAdvancedStartType.All, Array.Empty<IAdvancedStartModifier>(), null,
            false, Array.Empty<string>(), new[] { "vlandia" });

        Assert.Equal(new[] { "default", "outlaw", "beggar", "trader", "mercenary", "vassal", "king" }, policy.StartTypes);
        Assert.Equal(new[] { "trader", "mercenary", "vassal", "king" }, policy.WorldStartTypes);
        Assert.Equal(new[] { "mercenary", "vassal", "king" }, policy.KingdomStartTypes);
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
    public void ConfirmFirstResume_WaitAsksAgain_StartRunsOnceAndStopsAsking()
    {
        var advancedStart = new AdvancedStartInterface(null, null, null, null, null,
            Array.Empty<IAdvancedStartType>(), Array.Empty<IAdvancedStartModifier>());
        advancedStart.UpdateWorldStartsOffered(true);
        var shown = new List<InquiryData>();
        // The event is static, so only this test's popup is captured.
        Action<InquiryData, bool, bool> capture = (inquiry, _, _) =>
        {
            if (inquiry.TitleText == "Start the campaign?") shown.Add(inquiry);
        };
        int starts = 0;
        // Through reflection, since the publicized event's backing field makes the plain name ambiguous.
        EventInfo showInquiry = typeof(InformationManager).GetEvent("OnShowInquiry", BindingFlags.Public | BindingFlags.Static);

        showInquiry.AddEventHandler(null, capture);
        try
        {
            advancedStart.ConfirmFirstResume(() => starts++);
            shown[0].NegativeAction?.Invoke();
            advancedStart.ConfirmFirstResume(() => starts++);
            shown[1].AffirmativeAction();
        }
        finally
        {
            showInquiry.RemoveEventHandler(null, capture);
        }

        Assert.Equal(2, shown.Count);
        Assert.Equal(("Start", "Wait"), (shown[0].AffirmativeText, shown[0].NegativeText));
        Assert.Equal(1, starts);
        // Confirmed, so the next resume goes straight through without reading the clock.
        Assert.False(advancedStart.ResumeLocksWorldStarts());
    }

    [Fact]
    public void StartingOptionsVM_OpenedOnOptions_BackAsksToLeaveInsteadOfShowingTheCards()
    {
        int closes = 0;

        var startingOptions = new CoopCampaignStartingOptionsVM(new SandBox.AdvancedStartOptions.AdvancedStartOptions(),
            _ => { }, () => closes++, openOnOptions: true);
        Assert.True(startingOptions.IsASOShown);
        // The Back button the way Gauntlet runs it, which would otherwise show the cards and their Default Start.
        startingOptions.ExecuteCommand(nameof(CoopCampaignStartingOptionsVM.ExecuteCancel), Array.Empty<object>());

        Assert.Equal(1, closes);
        Assert.True(startingOptions.IsASOShown);
    }

    [Fact]
    public void CopyKingdomOption_LocksReadTheLatestPolicy_AndOpenOnTheFirstKingdom()
    {
        var advancedStart = new AdvancedStartInterface(null, null, null, null, null,
            Array.Empty<IAdvancedStartType>(), Array.Empty<IAdvancedStartModifier>());
        var joinable = new[] { "vlandia", "sturgia" };
        var opened = CreateVanillaPolicy(new[] { "default", "king" }, false, Array.Empty<string>(), joinable);
        advancedStart.UpdateServerPolicy(opened);
        var options = new SandBox.AdvancedStartOptions.AdvancedStartOptions();
        options.Add(new ListAdvancedStartOption("StartType", "start",
            new (string, ListAdvancedStartOption.ListItemCondition)[] { ("king", null) }, null, "king"));
        var kingdoms = advancedStart.CopyKingdomOption(new ListAdvancedStartOption("KingdomId", "start",
            new (string, ListAdvancedStartOption.ListItemCondition)[] { ("vlandia", null), ("sturgia", null) }, null), opened);
        options.Add(kingdoms);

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
        var advancedStart = new AdvancedStartInterface(null, null, null, null, null,
            Array.Empty<IAdvancedStartType>(), Array.Empty<IAdvancedStartModifier>());
        var policy = CreateVanillaPolicy(new[] { "outlaw" }, false, Array.Empty<string>(), new[] { "vlandia" });
        advancedStart.UpdateServerPolicy(policy);
        var options = new SandBox.AdvancedStartOptions.AdvancedStartOptions();
        var startTypes = advancedStart.CopyStartTypeOption(new ListAdvancedStartOption("StartType", "start",
            new (string, ListAdvancedStartOption.ListItemCondition)[] { ("default", null), ("outlaw", null), ("beggar", null) },
            null, "default"), policy);
        options.Add(startTypes);

        Assert.True(startTypes.GetItemCondition("default", options, out var reason));
        Assert.Equal("The host only offers this start when no other start can be picked.", reason.ToString());
        Assert.False(startTypes.GetItemCondition("outlaw", options, out _));
        Assert.Equal(new[] { "default", "outlaw" }, startTypes.GetItems().Select(item => item.Identifier));
        Assert.Equal("outlaw", startTypes.GetDefaultValue<string>());
    }

    [Fact]
    public void CreatePolicy_ListsOnlyOfferedModifiers()
    {
        var modifiers = new[] { new FakeModifier("PersonalShip", limit: 1), new FakeModifier("SwitchedOff", limit: 0) };

        var policy = AdvancedStartInterface.CreatePolicy(Array.Empty<IAdvancedStartType>(), modifiers, null,
            false, Array.Empty<string>(), new[] { "vlandia" });

        Assert.Equal(new Dictionary<string, int> { ["PersonalShip"] = 1 }, policy.ModifierLimits);
    }

    [Fact]
    public void OffersPickableStart_NullPolicy_IsFalse()
    {
        Assert.False(AdvancedStartInterface.OffersPickableStart(null));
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
    public void OffersPickableStart_NullArraysFromTheWire_CountAsEmpty(
        string[] startTypes, string[] traitStartTypes, bool worldStarted, bool expected)
    {
        var policy = new AdvancedStartPolicy(startTypes,
            worldStartTypes: traitStartTypes,
            kingdomStartTypes: traitStartTypes,
            modifierLimits: null,
            worldStarted: worldStarted,
            playerRuledKingdomIds: null,
            joinableKingdomIds: null);

        Assert.Equal(expected, AdvancedStartInterface.OffersPickableStart(policy));
    }

    [Theory]
    // The default start with a ticked modifier gets only the modifier.
    [InlineData("default", "True", true, true, false, true, true)]
    // A start the policy no longer lists falls back to the default start and still gets the ticked modifier.
    [InlineData("outlaw", "True", true, false, false, true, false)]
    // A ticked modifier the host doesn't offer is skipped.
    [InlineData("outlaw", "True", false, true, true, false, true)]
    // The client sends an unticked modifier as "False".
    [InlineData("outlaw", "False", true, true, true, false, true)]
    public void PickStart_RunsTickedOfferedModifiersWhateverTheStart(string startTypeId, string shipValue, bool shipOffered,
        bool startListed, bool expectStart, bool expectShip, bool expectApplies)
    {
        var outlaw = new FakeStartType("outlaw");
        var ship = new FakeModifier("PersonalShip", limit: shipOffered ? 1 : 0);
        var listed = startListed ? new[] { outlaw } : Array.Empty<IAdvancedStartType>();
        var policy = AdvancedStartInterface.CreatePolicy(listed, new[] { ship }, null,
            false, Array.Empty<string>(), new[] { "vlandia" });
        var selections = new[]
        {
            new AdvancedStartSelection("StartType", startTypeId),
            new AdvancedStartSelection("KingdomId", "vlandia"),
            new AdvancedStartSelection("PersonalShip", shipValue),
        };

        var expectedModifiers = expectShip
            ? new[] { ((IAdvancedStartModifier)ship, 1) }
            : Array.Empty<(IAdvancedStartModifier, int)>();

        var pick = AdvancedStartInterface.PickStart(policy, new[] { outlaw }, new[] { ship }, selections);

        Assert.Equal(expectStart ? outlaw : null, pick.StartType);
        Assert.Equal(expectedModifiers, pick.Modifiers);
        Assert.Equal(expectApplies, pick.StartApplies);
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
    public void PickStart_StartThePolicyNoLongerAllows_FallsBackToDefault(string startTypeId, string kingdomId,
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

    private sealed class FakeStartType : IAdvancedStartType
    {
        public FakeStartType(string id)
        {
            Id = id;
        }

        public string Id { get; }
        public bool ChangesWorld => false;
        public bool NeedsKingdom => false;
        public bool IsOffered(AdvancedStartConfigData config) => true;
        public bool CanRunInWorld() => true;
        public void Run(Hero hero, string kingdomId) => throw new NotSupportedException();
    }

    private sealed class FakeModifier : IAdvancedStartModifier
    {
        private readonly int limit;

        public FakeModifier(string optionId, int limit)
        {
            OptionId = optionId;
            this.limit = limit;
        }

        public string OptionId { get; }
        public int GetLimit(AdvancedStartConfigData config) => limit;
        public AdvancedStartOption CreateOption(int limit) => null;
        public void Run(Hero hero, int value) => throw new NotSupportedException();
    }
}
