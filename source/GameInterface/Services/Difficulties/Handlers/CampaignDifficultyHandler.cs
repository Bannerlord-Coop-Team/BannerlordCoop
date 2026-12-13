using Common;
using Common.Logging;
using Common.Messaging;
using GameInterface.Configuration;
using GameInterface.Services.GameState.Messages;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.Difficulties.Handlers;

/// <summary>
/// Applies the mod-config.json "difficulty" block to the hosted world once the
/// campaign is up (the CampaignOptions statics silently no-op without one).
/// Hosting side only: the CampaignOptions values live IN the save, so joining
/// clients inherit them with the join-time save transfer and autosaves persist
/// them — a client applying its own file would fight the server's world. A
/// configured key overrides the loaded world on every boot; an absent key leaves
/// the save's value alone. playerReceivedDamage is engine config (BannerlordConfig),
/// not save state, and the mod pushes the host's value to every client as a
/// join-time ServerOption.
/// </summary>
internal class CampaignDifficultyHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<CampaignDifficultyHandler>();

    private readonly IMessageBroker messageBroker;
    private readonly IModConfig modConfig;

    public CampaignDifficultyHandler(IMessageBroker messageBroker, IModConfig modConfig)
    {
        this.messageBroker = messageBroker;
        this.modConfig = modConfig;
        messageBroker.Subscribe<CampaignReady>(Handle_CampaignReady);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<CampaignReady>(Handle_CampaignReady);
    }

    internal void Handle_CampaignReady(MessagePayload<CampaignReady> payload)
    {
        if (ModInformation.IsClient) return;

        Apply();
    }

    /// <summary>Internal (not private) so tests can re-apply on demand.</summary>
    internal void Apply()
    {
        if (Campaign.Current?.Options == null)
        {
            Logger.Information("campaign difficulty NOT applied — the loaded game has no campaign options");
            return;
        }

        DifficultyConfigData config = modConfig.Data.Difficulty ?? new DifficultyConfigData();
        var effective = new List<string>();

        ApplyOption("playerReceivedDamage", config.PlayerReceivedDamage, effective,
            (CampaignOptions.Difficulty)BannerlordConfig.PlayerReceivedDamageDifficulty,
            v => BannerlordConfig.PlayerReceivedDamageDifficulty = (int)v);
        ApplyOption("playerTroopsReceivedDamage", config.PlayerTroopsReceivedDamage, effective,
            CampaignOptions.PlayerTroopsReceivedDamage, v => CampaignOptions.PlayerTroopsReceivedDamage = v);
        ApplyOption("combatAIDifficulty", config.CombatAIDifficulty, effective,
            CampaignOptions.CombatAIDifficulty, v => CampaignOptions.CombatAIDifficulty = v);
        ApplyOption("recruitmentDifficulty", config.RecruitmentDifficulty, effective,
            CampaignOptions.RecruitmentDifficulty, v => CampaignOptions.RecruitmentDifficulty = v);
        ApplyOption("playerMapMovementSpeed", config.PlayerMapMovementSpeed, effective,
            CampaignOptions.PlayerMapMovementSpeed, v => CampaignOptions.PlayerMapMovementSpeed = v);
        ApplyOption("stealthAndDisguiseDifficulty", config.StealthAndDisguiseDifficulty, effective,
            CampaignOptions.StealthAndDisguiseDifficulty, v => CampaignOptions.StealthAndDisguiseDifficulty = v);
        ApplyOption("persuasionSuccessChance", config.PersuasionSuccessChance, effective,
            CampaignOptions.PersuasionSuccessChance, v => CampaignOptions.PersuasionSuccessChance = v);
        ApplyOption("clanMemberDeathChance", config.ClanMemberDeathChance, effective,
            CampaignOptions.ClanMemberDeathChance, v => CampaignOptions.ClanMemberDeathChance = v);
        ApplyOption("battleDeath", config.BattleDeath, effective,
            CampaignOptions.BattleDeath, v => CampaignOptions.BattleDeath = v);

        // Positive polarity for the operator: birthAndDeath=true means the world
        // ages (births, natural deaths) — the engine flag is the inverse.
        ApplyToggle("birthAndDeath", config.BirthAndDeath, effective,
            !CampaignOptions.IsLifeDeathCycleDisabled, SetLifeDeathCycle);
        ApplyToggle("autoAllocateClanMemberPerks", config.AutoAllocateClanMemberPerks, effective,
            CampaignOptions.AutoAllocateClanMemberPerks, v => CampaignOptions.AutoAllocateClanMemberPerks = v);

        Logger.Information("difficulty (effective): {Effective}", string.Join(" ", effective));
    }

    /// <summary>By name, not ordinal — the game enum's numbering is not ours to rely on.</summary>
    private static CampaignOptions.Difficulty ToCampaign(DifficultyLevel level)
    {
        switch (level)
        {
            case DifficultyLevel.VeryEasy: return CampaignOptions.Difficulty.VeryEasy;
            case DifficultyLevel.Easy: return CampaignOptions.Difficulty.Easy;
            default: return CampaignOptions.Difficulty.Realistic;
        }
    }

    private static void ApplyOption(string key, DifficultyLevel? configuredLevel, List<string> effective,
        CampaignOptions.Difficulty current, Action<CampaignOptions.Difficulty> set)
    {
        if (configuredLevel != null)
        {
            CampaignOptions.Difficulty configured = ToCampaign(configuredLevel.Value);
            if (configured != current)
            {
                set(configured);
                Logger.Information("difficulty: {Key} {Current} -> {Configured} (mod-config.json)", key, current, configured);
                current = configured;
            }
        }
        effective.Add(key + "=" + current);
    }

    private static void ApplyToggle(string key, bool? configured, List<string> effective,
        bool current, Action<bool> set)
    {
        if (configured != null && configured.Value != current)
        {
            set(configured.Value);
            Logger.Information("difficulty: {Key} {Current} -> {Configured} (mod-config.json)", key, OnOff(current), OnOff(configured.Value));
            current = configured.Value;
        }
        effective.Add(key + "=" + OnOff(current));
    }

    /// <summary>
    /// Vanilla only sets the cycle at character creation. Hero.Age stays at _defaultAge while it is off and counts
    /// from _birthDay while it is on, so carry each living hero's age across the switch instead of letting it jump (#4867).
    /// </summary>
    private static void SetLifeDeathCycle(bool enabled)
    {
        var ages = Hero.AllAliveHeroes
            .Concat(Hero.DeadOrDisabledHeroes.Where(hero => hero.IsAlive))
            .Select(hero => (hero, hero.Age))
            .ToList();

        CampaignOptions.IsLifeDeathCycleDisabled = !enabled;

        foreach (var (hero, age) in ages)
            hero.SetBirthDay(CampaignTime.YearsFromNow(-age));
    }

    private static string OnOff(bool value) => value ? "on" : "off";
}
