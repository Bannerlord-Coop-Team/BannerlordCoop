using Common;
using Common.Logging;
using Coop.Api.Messaging;
using GameInterface.Configuration;
using GameInterface.Services.AdvancedStart.Data;
using GameInterface.Services.AdvancedStart.Messages;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.MobileParties.Data;
using GameInterface.Services.MobileParties.Messages.Behavior;
using GameInterface.Services.Players;
using GameInterface.Services.Time.Interfaces;
using SandBox.AdvancedStartOptions;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using TaleWorlds.ScreenSystem;
using StartOptionIds = TaleWorlds.CampaignSystem.AdvancedStartOptions.DefaultAdvancedStartOptions;
using StartOptions = SandBox.AdvancedStartOptions.AdvancedStartOptions;

namespace GameInterface.Services.AdvancedStart.Interfaces;

/// <summary>
/// Offers vanilla's advanced starting options to a joining player after character creation and applies the
/// picked start to their hero on the server, since the client creates its character in a throwaway campaign.
/// Members follow the order of a join.
/// </summary>
public interface IAdvancedStartInterface : IGameAbstraction
{
    /// <summary>Server, game thread: what a joining player may pick, or null when the host turned the window off.
    /// Also publishes <see cref="AdvancedStartPolicyChanged"/> the first time the campaign clock moves after this,
    /// so players still picking a start lock the world starts.</summary>
    AdvancedStartPolicy CreatePolicy();

    /// <summary>Client: stores the server's latest policy and re-checks the window if it's open, locking what is
    /// no longer offered and telling the player if their pick was one of them.</summary>
    void UpdateServerPolicy(AdvancedStartPolicy policy);

    /// <summary>Client: keeps the window shut for this join. A debug build calls it after skipping character
    /// creation for an automated join, which would otherwise stop at the window waiting for a pick.</summary>
    void SkipStartOptions();

    /// <summary>Client: whether the starting options window will open after character creation.</summary>
    bool WillShowStartOptions();

    /// <summary>Client: opens the starting options window filtered by the server's latest policy.
    /// Returns false when there is nothing to pick. Otherwise <paramref name="onJoin"/> gets the picks
    /// on confirm, <paramref name="onLeave"/> runs if the player confirms going back to the main menu, and
    /// <paramref name="onShown"/> runs once the window can be seen.</summary>
    bool TryShowStartOptions(Action<AdvancedStartSelection[]> onJoin, Action onLeave, Action onShown);

    /// <summary>Server: applies the picked start and ticked modifiers to a newly joined hero. Returns false when the
    /// start can no longer be applied, such as a king start for a kingdom another player took first, and the hero
    /// keeps the default start.</summary>
    bool ApplySelections(Hero hero, AdvancedStartSelection[] selections);

    /// <summary>Client: closes the window without running its callbacks and forgets this join's policy.</summary>
    void EndJoin();

    /// <summary>Server: whether the host's config offers any start that changes the world. Unlike <see cref="CreatePolicy"/>
    /// it reads only the config, so it can't fail a joiner's save snapshot.</summary>
    bool OffersWorldStarts();

    /// <summary>Client: stores whether the server offers world-changing starts, from its join-time server options.</summary>
    void UpdateWorldStartsOffered(bool offered);

    /// <summary>Client: runs <paramref name="onStart"/> at once, unless resuming the campaign now would lock the
    /// world-changing starts for players who haven't joined yet. Then the player is asked first, and waiting leaves
    /// the campaign paused until the next resume asks again.</summary>
    void RunAfterFirstResumeConfirmed(Action onStart);
}

/// <inheritdoc cref="IAdvancedStartInterface"/>
internal class AdvancedStartInterface : IAdvancedStartInterface
{
    private static readonly ILogger Logger = LogManager.GetLogger<AdvancedStartInterface>();

    internal const string WorldStartedLockId = "str_coop_advanced_start_world_started";
    internal const string NoKingdomLockId = "str_coop_advanced_start_no_kingdom";
    internal const string KingdomMissingLockId = "str_coop_advanced_start_kingdom_missing";
    internal const string KingdomRuledLockId = "str_coop_advanced_start_kingdom_ruled";
    internal const string DefaultStartOffLockId = "str_coop_advanced_start_default_off";

    private readonly IModConfig modConfig;
    private readonly IMessageBroker messageBroker;
    private readonly IMobilePartyBehaviorSnapshot behaviorSnapshot;
    private readonly IPlayerManager playerManager;
    private readonly IMapTimeTrackerInterface mapTimeTrackerInterface;
    private readonly IAdvancedStartType[] startTypes;
    private readonly IAdvancedStartModifier[] modifiers;

    private Campaign worldStartWatchCampaign;
    private AdvancedStartPolicy serverPolicy;
    private CoopStartingOptionsView startOptionsView;
    private bool startOptionsSkipped;
    private bool worldStartsOffered;
    // Client: the player agreed to the first resume, so they aren't asked again while the clock catches up.
    private bool firstResumeConfirmed;

    public AdvancedStartInterface(
        IModConfig modConfig,
        IMessageBroker messageBroker,
        IMobilePartyBehaviorSnapshot behaviorSnapshot,
        IPlayerManager playerManager,
        IMapTimeTrackerInterface mapTimeTrackerInterface,
        IEnumerable<IAdvancedStartType> startTypes,
        IEnumerable<IAdvancedStartModifier> modifiers)
    {
        this.modConfig = modConfig;
        this.messageBroker = messageBroker;
        this.behaviorSnapshot = behaviorSnapshot;
        this.playerManager = playerManager;
        this.mapTimeTrackerInterface = mapTimeTrackerInterface;
        this.startTypes = startTypes.ToArray();
        this.modifiers = modifiers.ToArray();
    }

    public AdvancedStartPolicy CreatePolicy()
    {
        var config = modConfig.Data.AdvancedStart;
        if (config?.Enabled == false) return null;

        WatchForWorldStart();

        var kingdoms = Enumerable.Empty<(string KingdomId, Kingdom Resolved)>();
        // A campaign started without vanilla's start options has no scenario data, which ResolveKingdom and the
        // kingdom starts can't read.
        if (Campaign.Current.AdvancedStartData != null)
        {
            // Through vanilla's ResolveKingdom, as the start itself does, so a world scenario's merged kingdoms
            // (an imperial pick joins the united empire) count and eliminated ones don't.
            kingdoms = Campaign.Current.Kingdoms.Select(kingdom => (kingdom.StringId,
                CampaignAdvancedStartingPlayerOptionsCampaignBehavior.ResolveKingdom(kingdom.StringId)));
        }
        var (joinableKingdomIds, playerRuledKingdomIds) = ClassifyKingdoms(kingdoms, clan => playerManager.Contains(clan));

        return BuildPolicy(startTypes.Where(startType => startType.CanRunInWorld()), modifiers, config,
            mapTimeTrackerInterface.HasCampaignStarted(), playerRuledKingdomIds, joinableKingdomIds);
    }

    private void WatchForWorldStart()
    {
        if (worldStartWatchCampaign == Campaign.Current || mapTimeTrackerInterface.HasCampaignStarted()) return;
        worldStartWatchCampaign = Campaign.Current;

        CampaignEvents.TickEvent.AddNonSerializedListener(this, _ =>
        {
            if (!mapTimeTrackerInterface.HasCampaignStarted()) return;

            CampaignEvents.TickEvent.ClearListeners(this);
            messageBroker.Publish(this, new AdvancedStartPolicyChanged());
        });
    }

    /// <summary>Which kingdoms a kingdom start can join, and which of those a player already rules, each by the id the
    /// window lists it under. Takes each id with the kingdom this world resolves it to, or null when there is none.</summary>
    internal static (string[] JoinableKingdomIds, string[] PlayerRuledKingdomIds) ClassifyKingdoms(
        IEnumerable<(string KingdomId, Kingdom Resolved)> kingdoms, Func<Clan, bool> isPlayerClan)
    {
        var joinable = kingdoms.Where(kingdom => kingdom.Resolved != null && !kingdom.Resolved.IsEliminated).ToArray();
        var playerRuled = joinable.Where(kingdom =>
            kingdom.Resolved.RulingClan != null && isPlayerClan(kingdom.Resolved.RulingClan));

        return (joinable.Select(kingdom => kingdom.KingdomId).ToArray(),
            playerRuled.Select(kingdom => kingdom.KingdomId).ToArray());
    }

    /// <summary>The policy offering the default start first, then each start type and modifier the host's config
    /// doesn't switch off. A switched off default start is still offered while no other start type can be picked.</summary>
    internal static AdvancedStartPolicy BuildPolicy(IEnumerable<IAdvancedStartType> startTypes,
        IEnumerable<IAdvancedStartModifier> modifiers, AdvancedStartConfigData config,
        bool worldStarted, string[] playerRuledKingdomIds, string[] joinableKingdomIds)
    {
        var offered = startTypes.Where(startType => startType.IsOffered(config)).ToArray();
        var offeredIds = offered.Select(startType => startType.Id).ToArray();
        var worldStartTypes = offered.Where(startType => startType.ChangesWorld).Select(startType => startType.Id).ToArray();
        var kingdomStartTypes = offered.Where(startType => startType.NeedsKingdom).Select(startType => startType.Id).ToArray();
        var modifierLimits = modifiers
            .Select(modifier => (modifier.OptionId, Limit: modifier.GetLimit(config)))
            .Where(modifier => modifier.Limit > 0)
            .ToDictionary(modifier => modifier.OptionId, modifier => modifier.Limit);

        AdvancedStartPolicy WithStartTypes(IEnumerable<string> ids) => new AdvancedStartPolicy(
            startTypes: ids.ToArray(),
            worldStartTypes: worldStartTypes,
            kingdomStartTypes: kingdomStartTypes,
            modifierLimits: modifierLimits,
            worldStarted: worldStarted,
            playerRuledKingdomIds: playerRuledKingdomIds,
            joinableKingdomIds: joinableKingdomIds);

        var withoutDefault = WithStartTypes(offeredIds);
        if (config?.Default == false && HasPickableStartType(withoutDefault)) return withoutDefault;

        return WithStartTypes(new[] { StartOptionIds.StartTypeDefaultId }.Concat(offeredIds));
    }

    /// <summary>Whether the policy offers a modifier, or any start other than the default that can be picked right now.</summary>
    internal static bool OffersPickableStart(AdvancedStartPolicy policy) =>
        policy != null && (policy.ModifierLimits.Count > 0 || HasPickableStartType(policy));

    private static bool HasPickableStartType(AdvancedStartPolicy policy) =>
        policy.StartTypes.Any(startType => startType != StartOptionIds.StartTypeDefaultId && IsPickable(policy, startType));

    private static bool OffersDefaultStart(AdvancedStartPolicy policy) =>
        policy.StartTypes.Contains(StartOptionIds.StartTypeDefaultId);

    private static bool IsPickable(AdvancedStartPolicy policy, string startType) =>
        GetStartTypeLockId(policy, startType, policy.JoinableKingdomIds) == null;

    /// <summary>The string id of why a start type can't be picked, or null when it can. A kingdom start needs one of
    /// <paramref name="kingdomIds"/> to be able to take it.</summary>
    internal static string GetStartTypeLockId(AdvancedStartPolicy policy, string startType, IEnumerable<string> kingdomIds)
    {
        if (startType == StartOptionIds.StartTypeDefaultId && !OffersDefaultStart(policy)) return DefaultStartOffLockId;
        if (policy.WorldStarted && policy.WorldStartTypes.Contains(startType)) return WorldStartedLockId;
        if (!policy.KingdomStartTypes.Contains(startType)) return null;

        bool anyKingdomCanTakeIt = kingdomIds.Any(kingdomId => GetKingdomLockId(policy, startType, kingdomId) == null);
        return anyKingdomCanTakeIt ? null : NoKingdomLockId;
    }

    /// <summary>The string id of why a kingdom start can't join this kingdom, or null when it can.</summary>
    internal static string GetKingdomLockId(AdvancedStartPolicy policy, string startType, string kingdomId)
    {
        if (!policy.JoinableKingdomIds.Contains(kingdomId)) return KingdomMissingLockId;
        if (startType == StartOptionIds.StartTypeKingId && policy.PlayerRuledKingdomIds.Contains(kingdomId))
            return KingdomRuledLockId;
        return null;
    }

    /// <summary>The start type the window opens on: vanilla's default, or the first start type that can be picked when
    /// the host switched the default off.</summary>
    internal static string GetOpeningStartType(AdvancedStartPolicy policy)
    {
        if (OffersDefaultStart(policy)) return StartOptionIds.StartTypeDefaultId;

        return policy.StartTypes.FirstOrDefault(startType => IsPickable(policy, startType)) ?? StartOptionIds.StartTypeDefaultId;
    }

    public void UpdateServerPolicy(AdvancedStartPolicy policy)
    {
        // Empty arrays and dictionaries arrive as null, so they're filled in once here and the rules read them plainly.
        if (policy != null)
        {
            policy = new AdvancedStartPolicy(
                startTypes: policy.StartTypes ?? Array.Empty<string>(),
                worldStartTypes: policy.WorldStartTypes ?? Array.Empty<string>(),
                kingdomStartTypes: policy.KingdomStartTypes ?? Array.Empty<string>(),
                modifierLimits: policy.ModifierLimits ?? new Dictionary<string, int>(),
                worldStarted: policy.WorldStarted,
                playerRuledKingdomIds: policy.PlayerRuledKingdomIds ?? Array.Empty<string>(),
                joinableKingdomIds: policy.JoinableKingdomIds ?? Array.Empty<string>());
        }

        serverPolicy = policy;
        startOptionsView?.Refresh();
    }

    public void SkipStartOptions()
    {
        startOptionsSkipped = true;
    }

    public bool WillShowStartOptions() => !startOptionsSkipped && OffersPickableStart(serverPolicy);

    public bool TryShowStartOptions(Action<AdvancedStartSelection[]> onJoin, Action onLeave, Action onShown)
    {
        if (!WillShowStartOptions()) return false;

        var policy = serverPolicy;
        var options = BuildOptions(AdvancedStartOptionsManager.CreateCampaignStartOptions(), policy);
        if (options == null) return false;

        var view = new CoopStartingOptionsView(
            options,
            picked => onJoin(ToSelections(picked)),
            onLeave,
            onShown,
            openOnOptions: !OffersDefaultStart(policy));
        ScreenManager.AddGlobalLayer(view, isFocusable: true);
        startOptionsView = view;
        return true;
    }

    /// <summary>The window's options: vanilla's start type and kingdom lists locked by the policy, then each offered
    /// modifier. Returns null when vanilla has no start type list.</summary>
    internal StartOptions BuildOptions(StartOptions vanillaOptions, AdvancedStartPolicy policy)
    {
        if (vanillaOptions.GetOption(StartOptionIds.StartTypeId) is not ListAdvancedStartOption startTypeOption)
        {
            Logger.Error("Vanilla starting options have no {OptionId} option", StartOptionIds.StartTypeId);
            return null;
        }

        // Locks read the latest policy, so a refresh picks up a change made after the window opened.
        Func<AdvancedStartPolicy> currentPolicy = () => serverPolicy ?? policy;

        var options = new StartOptions();
        // Each option shows in its own vanilla section, and a section with nothing shown is left out.
        options.Add(CopyStartTypeOption(startTypeOption, policy, currentPolicy));
        if (vanillaOptions.GetOption(StartOptionIds.KingdomIdKey) is ListAdvancedStartOption kingdomOption)
            options.Add(CopyKingdomOption(kingdomOption, currentPolicy));
        foreach (var modifier in modifiers)
        {
            if (!policy.ModifierLimits.TryGetValue(modifier.OptionId, out int limit)) continue;

            var modifierOption = modifier.CreateOption(limit) ?? vanillaOptions.GetOption(modifier.OptionId);
            if (modifierOption != null) options.Add(modifierOption);
        }

        return options;
    }

    /// <summary>Vanilla's start type list with only the starts <paramref name="policy"/> offers, locked by
    /// <paramref name="currentPolicy"/>. Vanilla's own item locks are left out: the host decides what's offered, not the
    /// joining player's single-player playthroughs.</summary>
    internal static ListAdvancedStartOption CopyStartTypeOption(ListAdvancedStartOption option, AdvancedStartPolicy policy,
        Func<AdvancedStartPolicy> currentPolicy) =>
        CopyListOption(option,
            // The default start stays listed when switched off, so it can unlock as the fallback once the others lock.
            startType => startType == StartOptionIds.StartTypeDefaultId || policy.StartTypes.Contains(startType),
            (options, startType) => GetStartTypeLockId(currentPolicy(), startType, ListedKingdomIds(options)),
            GetOpeningStartType(policy));

    /// <summary>Vanilla's kingdom list locked by <paramref name="currentPolicy"/>. Vanilla's own item locks are left out
    /// because they read world scenario options this window doesn't have.</summary>
    internal static ListAdvancedStartOption CopyKingdomOption(ListAdvancedStartOption option, Func<AdvancedStartPolicy> currentPolicy)
    {
        string defaultValue = option.GetDefaultValue<string>();
        // Vanilla's defaults to no kingdom, which a kingdom start can't use.
        if (string.IsNullOrEmpty(defaultValue))
            defaultValue = option.GetItems().Select(item => item.Identifier).FirstOrDefault();

        return CopyListOption(option,
            _ => true,
            (options, kingdomId) => GetKingdomLockId(currentPolicy(),
                options.GetOption(StartOptionIds.StartTypeId)?.GetValue<string>(), kingdomId),
            defaultValue);
    }

    /// <summary>The option with only the items <paramref name="keepItem"/> keeps, each locked while
    /// <paramref name="getLockId"/> returns the string id of a reason for it.</summary>
    private static ListAdvancedStartOption CopyListOption(ListAdvancedStartOption option, Func<string, bool> keepItem,
        Func<StartOptions, string, string> getLockId, string defaultValue)
    {
        var items = new List<(string Identifier, ListAdvancedStartOption.ListItemCondition Condition)>();
        foreach (var item in option.GetItems())
        {
            if (!keepItem(item.Identifier)) continue;

            ListAdvancedStartOption.ListItemCondition locked = (StartOptions options, out TextObject disabledText) =>
            {
                string lockId = getLockId(options, item.Identifier);
                disabledText = lockId == null ? null : GameTexts.FindText(lockId);
                return lockId != null;
            };
            items.Add((item.Identifier, locked));
        }

        return new ListAdvancedStartOption(option.StringId, option.CategoryId, items, option.GetIsHidden, defaultValue);
    }

    private static IEnumerable<string> ListedKingdomIds(StartOptions options) =>
        options.GetOption<ListAdvancedStartOption>(StartOptionIds.KingdomIdKey)?.GetItems().Select(item => item.Identifier)
        ?? Enumerable.Empty<string>();

    /// <summary>What the client sends: every option's value, not just changed ones, so the server doesn't need vanilla's
    /// defaults to read the pick. <see cref="ReadModifierValue"/> reads the modifiers back.</summary>
    internal static AdvancedStartSelection[] ToSelections(StartOptions picked) =>
        picked.GetAllOptions()
            .Select(option => new AdvancedStartSelection(option.StringId, option.Value.GetData()?.ToString()))
            .ToArray();

    // An on/off option is sent as "True" or "False" and a number option as its number.
    private static int ReadModifierValue(string value)
    {
        if (bool.TryParse(value, out bool ticked)) return ticked ? 1 : 0;
        return int.TryParse(value, out int number) ? number : 0;
    }

    public bool ApplySelections(Hero hero, AdvancedStartSelection[] selections)
    {
        bool applied = false;
        GameThread.RunSafe(() =>
        {
            // Picked against a fresh policy because the world can move on, or another player take the kingdom, after the window opened.
            applied = ApplyPick(hero, PickStart(CreatePolicy(), startTypes, modifiers, selections));
        }, blocking: true, context: nameof(ApplySelections));

        return applied;
    }

    // Returns whether the player got the start they picked.
    private bool ApplyPick(Hero hero, AdvancedStartPick pick)
    {
        if (pick.StartType == null && pick.Modifiers.Length == 0) return pick.StartApplies;

        bool applied = false;
        var party = hero.PartyBelongedTo;
        var oldKingdom = hero.Clan.Kingdom;
        try
        {
            using (new MainHeroSubstitutionScope(hero, party))
            {
                pick.StartType?.Run(hero, pick.KingdomId);
                // Before the modifiers, so one that throws doesn't report a start that did apply as failed.
                applied = pick.StartApplies;
                foreach (var (modifier, value) in pick.Modifiers)
                    modifier.Run(hero, value);
            }
        }
        catch (Exception exception)
        {
            Logger.Error(exception, "Failed partway through applying start type {StartType} to {Hero}", pick.StartType?.Id, hero.StringId);
        }

        // What the start already changed stays even if it threw partway, so every client still gets it.
        party.MemberRoster.UpdateVersion();
        ReplicateAppliedStart(hero, party, oldKingdom);
        return applied;
    }

    /// <summary>The start and modifiers to give a joining player, each modifier with its picked value capped at the
    /// host's limit. A start the policy no longer allows falls back to the default start, reported as not applied,
    /// and the modifiers still apply.</summary>
    internal static AdvancedStartPick PickStart(AdvancedStartPolicy policy, IEnumerable<IAdvancedStartType> startTypes,
        IEnumerable<IAdvancedStartModifier> modifiers, AdvancedStartSelection[] selections)
    {
        selections = selections ?? Array.Empty<AdvancedStartSelection>();
        string startTypeId = selections.FirstOrDefault(selection => selection.Id == StartOptionIds.StartTypeId)?.Value;
        string kingdomId = selections.FirstOrDefault(selection => selection.Id == StartOptionIds.KingdomIdKey)?.Value;

        var limits = policy?.ModifierLimits ?? new Dictionary<string, int>();
        var pickedModifiers = new List<(IAdvancedStartModifier Modifier, int Value)>();
        foreach (var modifier in modifiers)
        {
            if (!limits.TryGetValue(modifier.OptionId, out int limit)) continue;

            string picked = selections.FirstOrDefault(selection => selection.Id == modifier.OptionId)?.Value;
            int value = Math.Min(ReadModifierValue(picked), limit);
            if (value > 0) pickedModifiers.Add((modifier, value));
        }

        var startType = startTypes.FirstOrDefault(candidate => candidate.Id == startTypeId);
        bool startApplies = StartApplies(policy, startTypeId, startType, kingdomId);
        if (!startApplies)
            Logger.Warning("Start type {StartType} with kingdom {KingdomId} can't be applied; keeping the default start",
                startTypeId, kingdomId);

        return new AdvancedStartPick(startApplies ? startType : null, kingdomId, pickedModifiers.ToArray(), startApplies);
    }

    private static bool StartApplies(AdvancedStartPolicy policy, string startTypeId, IAdvancedStartType startType, string kingdomId)
    {
        // With the window off, the default start is the only one there is. One the host switched off is still what the
        // player gets, but reported as not applied.
        if (startTypeId == null || startTypeId == StartOptionIds.StartTypeDefaultId)
            return policy == null || OffersDefaultStart(policy);

        if (startType == null || policy == null || !policy.StartTypes.Contains(startType.Id)) return false;
        if (!IsPickable(policy, startType.Id)) return false;

        return !startType.NeedsKingdom || GetKingdomLockId(policy, startType.Id, kingdomId) == null;
    }

    // Sends what the start changed that doesn't replicate by itself.
    private void ReplicateAppliedStart(Hero hero, MobileParty party, Kingdom oldKingdom)
    {
        var clan = hero.Clan;

        // The start made the player a ruler, so players still picking a start can no longer take this kingdom.
        if (clan.Kingdom?.RulingClan == clan)
            messageBroker.Publish(this, new AdvancedStartPolicyChanged());

        // The start sets the party's position directly, which doesn't replicate, so force it like a teleport.
        if (behaviorSnapshot.TryCreate(party, out var movement))
        {
            movement.ForcePosition = true;
            movement.ResetMovementToHold = true;
            messageBroker.Publish(this, new UpdatePartyBehavior(ref movement));
        }

        // The party visual was built in hero setup, before the start changed the hero's equipment. Clients redraw
        // theirs as each equipment slot write reaches them.
        party.Party.SetVisualAsDirty();

        // Vanilla's kingdom starts set the clan's kingdom directly, which fires no kingdom change event, so other
        // clients' nameplates never pick up the clan's new banner colours. The event replicates to them.
        if (clan.Kingdom != oldKingdom)
        {
            var detail = clan.IsUnderMercenaryService
                ? ChangeKingdomAction.ChangeKingdomActionDetail.JoinAsMercenary
                : ChangeKingdomAction.ChangeKingdomActionDetail.JoinKingdom;
            CampaignEventDispatcher.Instance.OnClanChangedKingdom(clan, oldKingdom, clan.Kingdom, detail, showNotification: false);
        }
    }

    public void EndJoin()
    {
        startOptionsView?.Remove();
        startOptionsView = null;
        serverPolicy = null;
        startOptionsSkipped = false;
    }

    public bool OffersWorldStarts() => OffersWorldStarts(startTypes, modConfig.Data.AdvancedStart);

    internal static bool OffersWorldStarts(IEnumerable<IAdvancedStartType> startTypes, AdvancedStartConfigData config) =>
        config?.Enabled != false && startTypes.Any(startType => startType.ChangesWorld && startType.IsOffered(config));

    public void UpdateWorldStartsOffered(bool offered)
    {
        worldStartsOffered = offered;
    }

    public void RunAfterFirstResumeConfirmed(Action onStart)
    {
        if (!worldStartsOffered || firstResumeConfirmed || mapTimeTrackerInterface.HasCampaignStarted())
        {
            onStart();
            return;
        }

        // A press while this or another popup is up is dropped rather than stacking a second popup.
        if (InformationManager.IsAnyInquiryActive()) return;

        InformationManager.ShowInquiry(new InquiryData(
            GameTexts.FindText("str_coop_advanced_start_resume_title").ToString(),
            GameTexts.FindText("str_coop_advanced_start_resume_text").ToString(),
            true, true,
            GameTexts.FindText("str_coop_advanced_start_resume_confirm").ToString(),
            GameTexts.FindText("str_coop_advanced_start_resume_wait").ToString(),
            () =>
            {
                firstResumeConfirmed = true;
                onStart();
            },
            null));
    }
}
