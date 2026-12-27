using ProtoBuf;
using System.Collections.Generic;

namespace GameInterface.Configuration;

public class ModConfigProvider
{
    /// <summary>What the session runs on until a config is loaded (server) or received (client).
    /// Built from an all-absent <see cref="ModOptionsData"/> so every option falls back to its
    /// documented default. It has to go through that constructor: the options struct declares no
    /// parameterless one, so a plain <c>new ModOptions()</c> is just <c>default</c> — the property
    /// initializers below never run and every option reads back false/0.</summary>
    public static ModOptions ModOptions = new(new ModOptionsData());

    public static void LoadModConfig(ModOptionsData modOptionsData)
    {
        ModOptions = new(modOptionsData);
    }
}

[ProtoContract(SkipConstructor = true)]
public readonly struct ModOptions
{
    [ProtoMember(1)]
    public readonly bool FastForwardEnabled { get; } = true;
    [ProtoMember(2)]
    public readonly bool AutoPauseEnabled { get; } = true;
    [ProtoMember(3)]
    public readonly bool ClientsCanUseCheats { get; } = false;
    [ProtoMember(4)]
    public readonly bool GoldFoodInfluenceChangeInSettlements { get; } = false;
    [ProtoMember(5)]
    public readonly GoldFoodChangeMode GoldFoodInfluenceChangeInBattles { get; } = GoldFoodChangeMode.Disabled;
    [ProtoMember(6)]
    public readonly bool GoldFoodInfluenceChangeForDisconnectedPlayers { get; } = false;
    [ProtoMember(7)]
    public readonly int PlayerBattleAiJoinWindowHours { get; } = 6;
    [ProtoMember(8)]
    public readonly bool SpeedLimitWhilePlayersInBattle { get; } = true;
    [ProtoMember(9)]
    public readonly int WandererLimit { get; } = 32;
    [ProtoMember(10)]
    public readonly bool WandererLimitScalesWithPlayers { get; } = false;
    [ProtoMember(11)]
    public readonly int PlayerKingdomClanTierRequired { get; } = 4;
    [ProtoMember(12)]
    public readonly bool SmithingStaminaRecoveryOutsideSettlements { get; } = true;
    [ProtoMember(13)]
    public readonly float SmithingStaminaRecoveryMultiplier { get; } = 0.6f;
    [ProtoMember(14)]
    public readonly float MaximumLootersMultiplier { get; } = 1f;
    [ProtoMember(15)]
    public readonly float LooterPartySizeMultiplier { get; } = 1f;
    [ProtoMember(16)]
    public readonly LordDefectionRetryMode LordDefectionRetries { get; } = LordDefectionRetryMode.Vanilla;
    [ProtoMember(17)]  
    public readonly bool EnableHeroExecutions { get; } = true;
    [ProtoMember(18)]
    public readonly bool EnablePlayerClanMemberExecutions { get; } = true;
    [ProtoMember(19)]
    public readonly bool EnablePlayerExecutions { get; } = false;
    [ProtoMember(20)]
    public readonly bool ShowPlayerNameplates { get; } = true;
    [ProtoMember(21)]
    public readonly bool PlayerWoundedBattleEntry { get; } = true;
    [ProtoMember(22)]
    public bool VoiceEnabled { get; } = true;
    [ProtoMember(23)]
    public bool EnsureUnaffiliatedWanderers { get; } = true;

    [ProtoMember(24)]
    public readonly bool CoopClansEnabled { get; } = true;

    [ProtoMember(25)]
    public readonly bool BlockAiWarDeclarationsOnOfflinePlayers { get; } = false;
    [ProtoMember(26)]
    public readonly int SpawnRateWanderers { get; } = 1;
    [ProtoMember(27)]
    public readonly int KingdomDecisionVoteTimeoutSeconds { get; } = 60;
    [ProtoMember(28)]
    public readonly ClansAfterKingdomDestructionMode ClansAfterKingdomDestruction { get; } = ClansAfterKingdomDestructionMode.Vanilla;
    [ProtoMember(29)]
    public readonly int PostBattleAiAmnestySeconds { get; } = 0;
    [ProtoMember(30)]
    public readonly List<string> PreferredBattleHosts { get; } = new();
    [ProtoMember(31)]
    public readonly bool PvpBlockLeave { get; } = false;
    [ProtoMember(32)]
    public readonly int PvpResponseTimerSeconds { get; } = 0;
    [ProtoMember(33)]
    public readonly bool AllowClientTimeControls { get; } = true;
    [ProtoMember(34)]
    public readonly int MaxClansPerKingdom { get; } = 0;
    [ProtoMember(35)]
    public readonly bool MaxClansPerKingdomCountsMercenaries { get; } = false;
    [ProtoMember(36)]
    public readonly bool MapClickChangesTime { get; } = true;
    [ProtoMember(38)]
    public readonly bool PracticeBattlesEnabled { get; } = false;

    public ModOptions(ModOptions previous, bool? voiceEnabled = null, bool? practiceBattlesEnabled = null)
    {
        this = previous;
        VoiceEnabled = voiceEnabled ?? VoiceEnabled;
        PracticeBattlesEnabled = practiceBattlesEnabled ?? PracticeBattlesEnabled;
    }

    public ModOptions(ModOptionsData modOptionsData)
    {
        VoiceEnabled = modOptionsData.VoiceEnabled ?? VoiceEnabled;
        FastForwardEnabled = modOptionsData.FastForwardEnabled ?? FastForwardEnabled;
        AutoPauseEnabled = modOptionsData.AutoPauseEnabled ?? AutoPauseEnabled;
        AllowClientTimeControls = modOptionsData.AllowClientTimeControls ?? AllowClientTimeControls;
        MapClickChangesTime = modOptionsData.MapClickChangesTime ?? MapClickChangesTime;
        ClientsCanUseCheats = modOptionsData.ClientsCanUseCheats ?? ClientsCanUseCheats;
        GoldFoodInfluenceChangeInSettlements = modOptionsData.GoldFoodInfluenceChangeInSettlements ?? GoldFoodInfluenceChangeInSettlements;
        GoldFoodInfluenceChangeInBattles = modOptionsData.GoldFoodInfluenceChangeInBattles ?? GoldFoodInfluenceChangeInBattles;
        GoldFoodInfluenceChangeForDisconnectedPlayers = modOptionsData.GoldFoodInfluenceChangeForDisconnectedPlayers ?? GoldFoodInfluenceChangeForDisconnectedPlayers;
        BlockAiWarDeclarationsOnOfflinePlayers = modOptionsData.BlockAiWarDeclarationsOnOfflinePlayers ?? BlockAiWarDeclarationsOnOfflinePlayers;
        PlayerBattleAiJoinWindowHours = modOptionsData.PlayerBattleAiJoinWindowHours ?? PlayerBattleAiJoinWindowHours;
        PostBattleAiAmnestySeconds = modOptionsData.PostBattleAiAmnestySeconds ?? PostBattleAiAmnestySeconds;
        SpeedLimitWhilePlayersInBattle = modOptionsData.SpeedLimitWhilePlayersInBattle ?? SpeedLimitWhilePlayersInBattle;
        EnsureUnaffiliatedWanderers = modOptionsData.EnsureUnaffiliatedWanderers ?? EnsureUnaffiliatedWanderers;
        WandererLimit = modOptionsData.WandererLimit ?? WandererLimit;
        SpawnRateWanderers = modOptionsData.SpawnRateWanderers ?? SpawnRateWanderers;
        WandererLimitScalesWithPlayers = modOptionsData.WandererLimitScalesWithPlayers ?? WandererLimitScalesWithPlayers;
        PlayerKingdomClanTierRequired = modOptionsData.PlayerKingdomClanTierRequired ?? PlayerKingdomClanTierRequired;
        CoopClansEnabled = modOptionsData.CoopClansEnabled ?? CoopClansEnabled;
        SmithingStaminaRecoveryOutsideSettlements = modOptionsData.SmithingStaminaRecoveryOutsideSettlements ?? SmithingStaminaRecoveryOutsideSettlements;
        SmithingStaminaRecoveryMultiplier = modOptionsData.SmithingStaminaRecoveryMultiplier ?? SmithingStaminaRecoveryMultiplier;
        MaximumLootersMultiplier = modOptionsData.MaximumLootersMultiplier ?? MaximumLootersMultiplier;
        LooterPartySizeMultiplier = modOptionsData.LooterPartySizeMultiplier ?? LooterPartySizeMultiplier;
        LordDefectionRetries = modOptionsData.LordDefectionRetries ?? LordDefectionRetries;
        EnableHeroExecutions = modOptionsData.EnableHeroExecutions ?? EnableHeroExecutions;
        EnablePlayerClanMemberExecutions = modOptionsData.EnablePlayerClanMemberExecutions ?? EnablePlayerClanMemberExecutions;
        EnablePlayerExecutions = modOptionsData.EnablePlayerExecutions ?? EnablePlayerExecutions;
        ShowPlayerNameplates = modOptionsData.ShowPlayerNameplates ?? ShowPlayerNameplates;
        PlayerWoundedBattleEntry = modOptionsData.PlayerWoundedBattleEntry ?? PlayerWoundedBattleEntry;
        PracticeBattlesEnabled = modOptionsData.PracticeBattlesEnabled ?? PracticeBattlesEnabled;
        KingdomDecisionVoteTimeoutSeconds = modOptionsData.KingdomDecisionVoteTimeoutSeconds ?? KingdomDecisionVoteTimeoutSeconds;
        ClansAfterKingdomDestruction = modOptionsData.ClansAfterKingdomDestruction ?? ClansAfterKingdomDestruction;
        PreferredBattleHosts = modOptionsData.PreferredBattleHosts?.FindAll(id => id != null) ?? PreferredBattleHosts;
        PvpBlockLeave = modOptionsData.PvpBlockLeave ?? PvpBlockLeave;
        PvpResponseTimerSeconds = modOptionsData.PvpResponseTimerSeconds ?? PvpResponseTimerSeconds;
        MaxClansPerKingdom = modOptionsData.MaxClansPerKingdom ?? MaxClansPerKingdom;
        MaxClansPerKingdomCountsMercenaries = modOptionsData.MaxClansPerKingdomCountsMercenaries ?? MaxClansPerKingdomCountsMercenaries;
    }
}
