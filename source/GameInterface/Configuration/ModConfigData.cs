using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;

namespace GameInterface.Configuration;

/// <summary>Describes a managed option for the shipped catalog. Specify <see cref="AvailableSince"/> for every option.</summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false)]
public sealed class ManagedConfigOptionAttribute : Attribute
{
    public string Label { get; set; }
    /// <summary>The value must exceed this sibling property, named with nameof.</summary>
    public string GreaterThan { get; set; }
    public string AvailableSince { get; set; }
    // NaN uses the underlying C# type limit.
    public double Min { get; set; } = double.NaN;
    public double Max { get; set; } = double.NaN;
    /// <summary>Item kind of a list option for the website; only "steamId64" is accepted.</summary>
    public string ItemFormat { get; set; }
    /// <summary>Raises positive values below this threshold to the threshold and leaves zero unchanged.</summary>
    public int CoercePositiveBelow { get; set; }
}

/// <summary>
/// THE mod-config.json schema: one explicit property per key — the class IS the
/// schema, adding a property adds the key. Gameplay/mod settings only; process
/// settings (ports, saves, passwords) live in the dedicated server's
/// server-config.json. Nullable means the owning consumer uses
/// its documented default or leaves the loaded world's value alone. Keys the file has that the schema
/// doesn't land in <see cref="UnknownKeys"/> for the load warning.
/// </summary>
public sealed class ModConfigData
{
    /// <summary>Campaign difficulty block, applied by CampaignDifficultyHandler
    /// on the hosting side once the campaign is up.</summary>
    public DifficultyConfigData Difficulty { get; set; } = new DifficultyConfigData();

    public ModOptionsData ModOptions { get; set; } = new ModOptionsData();

    public VoiceConfigData Voice { get; set; } = new VoiceConfigData();

    public AdvancedStartConfigData AdvancedStart { get; set; } = new AdvancedStartConfigData();

    [JsonExtensionData]
    public IDictionary<string, JToken> UnknownKeys { get; set; }
}

/// <summary>
/// The "advancedStart" block: which advanced starting options a joining player
/// is offered after character creation. Read by AdvancedStartInterface on the server.
/// Every key after Enabled is an option in the window, and a missing key offers it. false hides an option,
/// except Default, which stays listed but locked. MaxSiblings is a number, and 0 hides it.
/// </summary>
public sealed class AdvancedStartConfigData
{
    internal const int DefaultMaxSiblings = 3;
    internal const int SiblingsCap = 10;

    /// <summary>false: joining players never see the starting options window. Defaults to true.</summary>
    [ManagedConfigOption(Label = "Offer advanced starting options", AvailableSince = "0.1.10")]
    public bool? Enabled { get; set; }

    /// <summary>false: the default start is only offered while no other start type can be picked.</summary>
    [ManagedConfigOption(Label = "Offer the default start", AvailableSince = "0.1.10")]
    public bool? Default { get; set; }

    [ManagedConfigOption(Label = "Offer the outlaw start", AvailableSince = "0.1.10")]
    public bool? Outlaw { get; set; }

    [ManagedConfigOption(Label = "Offer the beggar start", AvailableSince = "0.1.10")]
    public bool? Beggar { get; set; }

    [ManagedConfigOption(Label = "Offer the trader start", AvailableSince = "0.1.10")]
    public bool? Trader { get; set; }

    [ManagedConfigOption(Label = "Offer the mercenary start", AvailableSince = "0.1.10")]
    public bool? Mercenary { get; set; }

    [ManagedConfigOption(Label = "Offer the vassal start", AvailableSince = "0.1.10")]
    public bool? Vassal { get; set; }

    [ManagedConfigOption(Label = "Offer the king start", AvailableSince = "0.1.10")]
    public bool? King { get; set; }

    [ManagedConfigOption(Label = "Offer the fleet admiral start (War Sails)", AvailableSince = "0.1.10")]
    public bool? FleetAdmiral { get; set; }

    [ManagedConfigOption(Label = "Offer the merchant venturer start (War Sails)", AvailableSince = "0.1.10")]
    public bool? MerchantVenturer { get; set; }

    [ManagedConfigOption(Label = "Offer a personal ship (War Sails)", AvailableSince = "0.1.10")]
    public bool? PersonalShip { get; set; }

    [ManagedConfigOption(Label = "Maximum siblings", AvailableSince = "0.1.10", Min = 0, Max = SiblingsCap)]
    public int? MaxSiblings { get; set; }

    [JsonExtensionData]
    public IDictionary<string, JToken> UnknownKeys { get; set; }
}

/// <summary>
/// The "difficulty" block. Properties remain nullable so malformed or unreadable
/// input can fall back safely. ModConfig adds settings missing from the shipped template
/// before a normal load, while commented-out keys stay null. CampaignOptions values live IN the save, so joining
/// clients inherit them with the join-time save transfer. PlayerReceivedDamage is
/// engine config and is pushed to clients as a join-time ServerOption.
/// </summary>
public sealed class DifficultyConfigData
{
    [ManagedConfigOption(Label = "Damage to players", AvailableSince = "0.1.1")]
    public DifficultyLevel? PlayerReceivedDamage { get; set; }

    [ManagedConfigOption(Label = "Damage to player troops", AvailableSince = "0.1.1")]
    public DifficultyLevel? PlayerTroopsReceivedDamage { get; set; }

    [ManagedConfigOption(Label = "Combat AI difficulty", AvailableSince = "0.1.1")]
    public DifficultyLevel? CombatAIDifficulty { get; set; }

    [ManagedConfigOption(Label = "Recruitment difficulty", AvailableSince = "0.1.1")]
    public DifficultyLevel? RecruitmentDifficulty { get; set; }

    [ManagedConfigOption(Label = "Player movement speed on the map", AvailableSince = "0.1.1")]
    public DifficultyLevel? PlayerMapMovementSpeed { get; set; }

    [ManagedConfigOption(Label = "Stealth and disguise difficulty", AvailableSince = "0.1.1")]
    public DifficultyLevel? StealthAndDisguiseDifficulty { get; set; }

    [ManagedConfigOption(Label = "Persuasion success chance", AvailableSince = "0.1.1")]
    public DifficultyLevel? PersuasionSuccessChance { get; set; }

    [ManagedConfigOption(Label = "Clan member death chance", AvailableSince = "0.1.1")]
    public DifficultyLevel? ClanMemberDeathChance { get; set; }

    [ManagedConfigOption(Label = "Hero deaths in battle", AvailableSince = "0.1.1")]
    public DifficultyLevel? BattleDeath { get; set; }

    /// <summary>Positive polarity for the operator: true = the world ages
    /// (births, natural deaths) — the engine flag is the inverse.</summary>
    [ManagedConfigOption(Label = "Births, aging and natural deaths", AvailableSince = "0.1.1")]
    public bool? BirthAndDeath { get; set; }

    [ManagedConfigOption(Label = "Automatically assign clan member perks", AvailableSince = "0.1.1")]
    public bool? AutoAllocateClanMemberPerks { get; set; }

    [JsonExtensionData]
    public IDictionary<string, JToken> UnknownKeys { get; set; }
}

/// <summary>Difficulty levels as the game names them; serialized as strings
/// ("VeryEasy" | "Easy" | "Realistic", case-insensitive) in mod-config.json.
/// Mirrors TaleWorlds' CampaignOptions.Difficulty (mapped by name, not ordinal,
/// in CampaignDifficultyHandler).</summary>
public enum DifficultyLevel
{
    VeryEasy,
    Easy,
    Realistic,
}

public sealed class ModOptionsData
{
    public const int MinimumBattleSize = 200;
    public const int MaximumBattleSize = 1000;
    internal const int DisabledAiJoinWindowHours = 0;
    internal const int DisabledPostBattleAiAmnestySeconds = 0;
    internal const float MinimumLooterMultiplier = 0f;
    internal const int DisabledPvpResponseTimerSeconds = 0;
    internal const int UnlimitedClansPerKingdom = 0;

    // Give a player time to read the dialog even with a very short timer.
    internal const int MinimumPvpResponseTimerSeconds = 10;

    [ManagedConfigOption(Label = "Enable voice chat", AvailableSince = "0.1.6")]
    public bool? VoiceEnabled { get; set; }

    [ManagedConfigOption(Label = "Battle size", AvailableSince = "0.1.3", Min = MinimumBattleSize, Max = MaximumBattleSize)]
    public int? BattleSize { get; set; }

    [ManagedConfigOption(Label = "Allow fast forward", AvailableSince = "0.1.2")]
    public bool? FastForwardEnabled { get; set; }

    [ManagedConfigOption(Label = "Enable automatic pauses", AvailableSince = "0.1.2")]
    public bool? AutoPauseEnabled { get; set; }

    [ManagedConfigOption(Label = "Allow players to control time", AvailableSince = "0.1.8")]
    public bool? AllowClientTimeControls { get; set; }

    [ManagedConfigOption(Label = "Change time on map clicks", AvailableSince = "0.1.9")]
    public bool? MapClickChangesTime { get; set; }

    [ManagedConfigOption(Label = "Allow players to use cheats", AvailableSince = "0.1.2")]
    public bool? ClientsCanUseCheats { get; set; }

    [ManagedConfigOption(Label = "Gold, food and influence changes in settlements", AvailableSince = "0.1.2")]
    public bool? GoldFoodInfluenceChangeInSettlements { get; set; }

    [ManagedConfigOption(Label = "Gold, food and influence changes in battles", AvailableSince = "0.1.2")]
    public GoldFoodChangeMode? GoldFoodInfluenceChangeInBattles { get; set; }

    [ManagedConfigOption(Label = "Gold, food and influence changes for disconnected players", AvailableSince = "0.1.2")]
    public bool? GoldFoodInfluenceChangeForDisconnectedPlayers { get; set; }

    [ManagedConfigOption(Label = "Block AI declarations of war against offline players", AvailableSince = "0.1.6")]
    public bool? BlockAiWarDeclarationsOnOfflinePlayers { get; set; }

    [ManagedConfigOption(Label = "Block AI sieges and raids by and against offline players", AvailableSince = "0.1.10")]
    public bool? BlockAiSiegesAndRaidsForOfflinePlayers { get; set; }

    [ManagedConfigOption(Label = "Heroes who stop aging while their player is offline", AvailableSince = "0.1.10")]
    public OfflineAgingScope? OfflineAging { get; set; }

    [ManagedConfigOption(Label = "Time for AI parties to join player battles (hours)", AvailableSince = "0.1.2", Min = DisabledAiJoinWindowHours)]
    public int? PlayerBattleAiJoinWindowHours { get; set; }

    [ManagedConfigOption(Label = "Protection from AI attacks after battle (seconds)", AvailableSince = "0.1.8", Min = DisabledPostBattleAiAmnestySeconds)]
    public int? PostBattleAiAmnestySeconds { get; set; }

    [ManagedConfigOption(Label = "Limit speed while players are in battle", AvailableSince = "0.1.2")]
    public bool? SpeedLimitWhilePlayersInBattle { get; set; }

    [ManagedConfigOption(Label = "Keep unaffiliated wanderers available", AvailableSince = "0.1.6")]
    public bool? EnsureUnaffiliatedWanderers { get; set; }

    [ManagedConfigOption(Label = "Wanderer limit", AvailableSince = "0.1.2")]
    public int? WandererLimit { get; set; }

    [ManagedConfigOption(Label = "Wanderers spawned per day", AvailableSince = "0.1.7")]
    public int? SpawnRateWanderers { get; set; }

    [ManagedConfigOption(Label = "Scale the wanderer limit with player count", AvailableSince = "0.1.2")]
    public bool? WandererLimitScalesWithPlayers { get; set; }

    [ManagedConfigOption(Label = "Clan tier required to found a kingdom", AvailableSince = "0.1.2")]
    public int? PlayerKingdomClanTierRequired { get; set; }

    [ManagedConfigOption(Label = "Allow players to share clans", AvailableSince = "0.1.6")]
    public bool? CoopClansEnabled { get; set; }

    [ManagedConfigOption(Label = "Recover smithing stamina outside settlements", AvailableSince = "0.1.2")]
    public bool? SmithingStaminaRecoveryOutsideSettlements { get; set; }

    [ManagedConfigOption(Label = "Smithing stamina recovery multiplier", AvailableSince = "0.1.2")]
    public float? SmithingStaminaRecoveryMultiplier { get; set; }

    [ManagedConfigOption(Label = "Looter party count multiplier", AvailableSince = "0.1.2", Min = MinimumLooterMultiplier)]
    public float? MaximumLootersMultiplier { get; set; }

    [ManagedConfigOption(Label = "Looter party size multiplier", AvailableSince = "0.1.3", Min = MinimumLooterMultiplier)]
    public float? LooterPartySizeMultiplier { get; set; }

    [ManagedConfigOption(Label = "Lord recruitment retries", AvailableSince = "0.1.2")]
    public LordDefectionRetryMode? LordDefectionRetries { get; set; }
  
    [ManagedConfigOption(Label = "Allow hero executions", AvailableSince = "0.1.2")]
    public bool? EnableHeroExecutions { get; set; }

    [ManagedConfigOption(Label = "Allow executions of player clan members", AvailableSince = "0.1.2")]
    public bool? EnablePlayerClanMemberExecutions { get; set; }

    [ManagedConfigOption(Label = "Allow player executions", AvailableSince = "0.1.6")]
    public bool? EnablePlayerExecutions { get; set; }
    
    [ManagedConfigOption(Label = "Allow wounded players to join battles", AvailableSince = "0.1.4")]
    public bool? PlayerWoundedBattleEntry { get; set; }

    [ManagedConfigOption(Label = "Show player nameplates", AvailableSince = "0.1.3")]
    public bool? ShowPlayerNameplates { get; set; }

    [ManagedConfigOption(Label = "Kingdom vote timeout (seconds)", AvailableSince = "0.1.7")]
    public int? KingdomDecisionVoteTimeoutSeconds { get; set; }

    [ManagedConfigOption(Label = "Clans after kingdom destruction", AvailableSince = "0.1.8")]
    public ClansAfterKingdomDestructionMode? ClansAfterKingdomDestruction { get; set; }

    [ManagedConfigOption(Label = "Preferred battle hosts (Steam IDs in priority order)",
        AvailableSince = "0.1.8", ItemFormat = "steamId64")]
    public List<string> PreferredBattleHosts { get; set; }

    [ManagedConfigOption(Label = "Stop players leaving hostile PvP encounters", AvailableSince = "0.1.8")]
    public bool? PvpBlockLeave { get; set; }

    [ManagedConfigOption(Label = "PvP response time (seconds)",
        AvailableSince = "0.1.8", Min = DisabledPvpResponseTimerSeconds, CoercePositiveBelow = MinimumPvpResponseTimerSeconds)]
    public int? PvpResponseTimerSeconds { get; set; }

    [ManagedConfigOption(Label = "Maximum clans per kingdom", AvailableSince = "0.1.8", Min = UnlimitedClansPerKingdom)]
    public int? MaxClansPerKingdom { get; set; }

    [ManagedConfigOption(Label = "Count mercenaries toward the clan limit", AvailableSince = "0.1.8")]
    public bool? MaxClansPerKingdomCountsMercenaries { get; set; }

    /// <summary>Whether a dedicated server runs War Sails (NavalDLC) co-op. It parses the file itself; declared so the key isn't reported as unknown.</summary>
    [ManagedConfigOption(Label = "Enable War Sails", AvailableSince = "0.1.8")]
    public bool? WarSails { get; set; }

    [JsonExtensionData]
    public IDictionary<string, JToken> UnknownKeys { get; set; }
}

/// <summary>
/// How long a lord remembers refusing a recruitment attempt.
/// </summary>
/// <remarks>
/// Vanilla blocks the lord for one in-game season after a refused attempt. That
/// bookkeeping is filled in only by the machine that ran the conversation, so co-op has to choose
/// what a client's list means.
/// </remarks>
public enum LordDefectionRetryMode
{
    /// <summary>Vanilla: a refusal blocks that lord for one in-game season, then expires.</summary>
    Vanilla,

    /// <summary>A refusal blocks that lord for the rest of the session.</summary>
    NeverExpire,

    /// <summary>A refusal never blocks; the lord can be asked again straight away.</summary>
    AlwaysRetry
}

/// <summary>
/// What happens to clans left without a kingdom after their kingdom is destroyed.
/// </summary>
public enum ClansAfterKingdomDestructionMode
{
    Vanilla,
    KeepClans
}

/// <summary>
/// Whose age stands still while their player is offline: the player's hero, plus their family, party or clan.
/// </summary>
public enum OfflineAgingScope
{
    Off,
    Self,
    Family,
    Party,
    Clan
}

public enum GoldFoodChangeMode
{
    Disabled,
    OneDayMax,
    Enabled
}
