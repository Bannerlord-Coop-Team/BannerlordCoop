using GameInterface.Configuration;
using GameInterface.Services.CampaignService.Messages;
using ProtoBuf;
using ProtoBuf.Meta;

namespace Coop.IntegrationTests.Serialization
{
    /// <summary>
    /// Locks the wire contract for <see cref="NetworkLoadModConfig"/> — the message that pushes the
    /// host's resolved options to every client.
    /// <para>
    /// The shape is unusual and the mistake it invites is invisible: <see cref="ModOptions"/> carries
    /// property initializers that are NOT the protobuf defaults, so an option whose documented default
    /// is <c>true</c> travels as an OMITTED field when the operator configures it <c>false</c>, and
    /// arrives correctly only because deserialization starts from a zeroed struct. Nothing about that
    /// is visible at a call site: get it wrong and clients silently keep their own defaults for every
    /// option the host turned off, with no error anywhere.
    /// </para>
    /// <para>
    /// Measured while writing these (protobuf-net 3.2.56): declaring a parameterless constructor on
    /// <see cref="ModOptions"/> does NOT break this — protobuf-net builds value types as
    /// <c>default</c> and never calls it, on the plain model and on a <c>UseConstructor</c> one alike.
    /// These tests assert the contract itself rather than that one hypothesis, so they still bite if
    /// the wire shape is changed some other way (member optionality, <c>SkipConstructor</c>, an added
    /// <c>[DefaultValue]</c>).
    /// </para>
    /// </summary>
    public class ModConfigNetworkMessageSerializationTest
    {
        /// <summary>Every option set to the value protobuf treats as absent — the direction that only
        /// survives because the receiver starts zeroed. <c>GoldFoodChangeMode.Disabled</c> is enum 0,
        /// so it is omitted too.</summary>
        [Fact]
        public void NetworkLoadModConfig_RoundTrips_OptionsTurnedOff()
        {
            var options = AllOptionsOff();

            var copy = RoundTrip(new NetworkLoadModConfig(options)).ModOptions;

            AssertAllOptionsOff(copy);
        }

        /// <summary>The same, through a model told to build the struct via its constructor. Wine-Mono
        /// rejects protobuf-net's uninitialized-object factory for value types, so
        /// <c>ProtoBufSerializer.ConfigureMonoValueType</c> forces exactly this on Linux/Proton
        /// clients, on the stated assumption that the no-factory path still yields a zeroed value.
        /// This pins that assumption for the one message whose correctness depends on it.</summary>
        [Fact]
        public void NetworkLoadModConfig_RoundTrips_OptionsTurnedOff_WhenModelUsesTheConstructor()
        {
            var model = RuntimeTypeModel.Create();
            model.Add(typeof(ModOptions), applyDefaultBehaviour: true).UseConstructor = true;
            model.Add(typeof(NetworkLoadModConfig), applyDefaultBehaviour: true).UseConstructor = true;

            var copy = RoundTrip(new NetworkLoadModConfig(AllOptionsOff()), model).ModOptions;

            AssertAllOptionsOff(copy);
        }

        /// <summary>The ordinary direction: configured values that differ from both the documented
        /// defaults and protobuf's zero arrive intact.</summary>
        [Fact]
        public void NetworkLoadModConfig_RoundTrips_ConfiguredValues()
        {
            var options = new ModOptions(new ModOptionsData
            {
                ClientsCanUseCheats = true,
                GoldFoodInfluenceChangeInSettlements = true,
                GoldFoodInfluenceChangeInBattles = GoldFoodChangeMode.Enabled,
                GoldFoodInfluenceChangeForDisconnectedPlayers = true,
                PlayerBattleAiJoinWindowHours = 6,
                PostBattleAiAmnestySeconds = 45,
                KingdomDecisionVoteTimeoutSeconds = 600,
                EnsureUnaffiliatedWanderers = false,
                WandererLimit = 64,
                SpawnRateWanderers = 2,
                WandererLimitScalesWithPlayers = true,
                PlayerKingdomClanTierRequired = 2,
                SmithingStaminaRecoveryMultiplier = 2.5f,
                MaximumLootersMultiplier = 0.25f,
                LooterPartySizeMultiplier = 0.33f,
                EnableHeroExecutions = true,
                EnablePlayerClanMemberExecutions = true,
                EnablePlayerExecutions = true,
                ShowPlayerNameplates = true,
                PlayerWoundedBattleEntry = false,
                BlockAiWarDeclarationsOnOfflinePlayers = true,
                BlockAiDiplomacyOnOfflinePlayers = true,
                ClansAfterKingdomDestruction = ClansAfterKingdomDestructionMode.KeepClans,
                PreferredBattleHosts = new List<string> { "76561198000000002", "76561198000000001" },
                PvpBlockLeave = true,
                PvpResponseTimerSeconds = 30,
                MaxClansPerKingdom = 12,
                MaxClansPerKingdomCountsMercenaries = true,
            });

            var copy = RoundTrip(new NetworkLoadModConfig(options)).ModOptions;

            Assert.True(copy.ClientsCanUseCheats);
            Assert.True(copy.GoldFoodInfluenceChangeInSettlements);
            Assert.Equal(GoldFoodChangeMode.Enabled, copy.GoldFoodInfluenceChangeInBattles);
            Assert.True(copy.GoldFoodInfluenceChangeForDisconnectedPlayers);
            Assert.Equal(6, copy.PlayerBattleAiJoinWindowHours);
            Assert.Equal(45, copy.PostBattleAiAmnestySeconds);
            Assert.Equal(600, copy.KingdomDecisionVoteTimeoutSeconds);
            Assert.False(copy.EnsureUnaffiliatedWanderers);
            Assert.Equal(64, copy.WandererLimit);
            Assert.Equal(2, copy.SpawnRateWanderers);
            Assert.True(copy.WandererLimitScalesWithPlayers);
            Assert.Equal(2, copy.PlayerKingdomClanTierRequired);
            Assert.Equal(2.5f, copy.SmithingStaminaRecoveryMultiplier);
            Assert.Equal(0.25f, copy.MaximumLootersMultiplier);
            Assert.Equal(0.33f, copy.LooterPartySizeMultiplier);
            Assert.True(copy.EnableHeroExecutions);
            Assert.True(copy.EnablePlayerClanMemberExecutions);
            Assert.True(copy.EnablePlayerExecutions);
            Assert.False(copy.PlayerWoundedBattleEntry);
            Assert.True(copy.BlockAiWarDeclarationsOnOfflinePlayers);
            Assert.True(copy.BlockAiDiplomacyOnOfflinePlayers);
            Assert.Equal(ClansAfterKingdomDestructionMode.KeepClans, copy.ClansAfterKingdomDestruction);
            Assert.Equal(new[] { "76561198000000002", "76561198000000001" }, copy.PreferredBattleHosts);
            Assert.True(copy.PvpBlockLeave);
            Assert.Equal(30, copy.PvpResponseTimerSeconds);
            Assert.Equal(12, copy.MaxClansPerKingdom);
            Assert.True(copy.MaxClansPerKingdomCountsMercenaries);

            // Keys the operator left absent still resolve to the documented defaults, not to zero.
            Assert.True(copy.FastForwardEnabled);
            Assert.True(copy.AutoPauseEnabled);
            Assert.True(copy.AllowClientTimeControls);
            Assert.True(copy.MapClickChangesTime);
            Assert.True(copy.SpeedLimitWhilePlayersInBattle);
            Assert.True(copy.ShowPlayerNameplates);
            Assert.True(copy.CoopClansEnabled);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public void NetworkLoadModConfig_RoundTrips_VoiceAndWoundedEntryIndependently(
            bool voiceEnabled, bool playerWoundedBattleEntry)
        {
            var options = new ModOptions(new ModOptionsData
            {
                VoiceEnabled = voiceEnabled,
                PlayerWoundedBattleEntry = playerWoundedBattleEntry,
            });

            var copy = RoundTrip(new NetworkLoadModConfig(options)).ModOptions;

            Assert.Equal(voiceEnabled, copy.VoiceEnabled);
            Assert.Equal(playerWoundedBattleEntry, copy.PlayerWoundedBattleEntry);
        }

        private static ModOptions AllOptionsOff() => new(new ModOptionsData
        {
            FastForwardEnabled = false,
            AutoPauseEnabled = false,
            AllowClientTimeControls = false,
            MapClickChangesTime = false,
            ClientsCanUseCheats = false,
            GoldFoodInfluenceChangeInSettlements = false,
            GoldFoodInfluenceChangeInBattles = GoldFoodChangeMode.Disabled,
            GoldFoodInfluenceChangeForDisconnectedPlayers = false,
            PlayerBattleAiJoinWindowHours = 0,
            PostBattleAiAmnestySeconds = 0,
            KingdomDecisionVoteTimeoutSeconds = 0,
            SpeedLimitWhilePlayersInBattle = false,
            EnsureUnaffiliatedWanderers = false,
            WandererLimit = 0,
            SpawnRateWanderers = 0,
            WandererLimitScalesWithPlayers = false,
            PlayerKingdomClanTierRequired = 0,
            SmithingStaminaRecoveryOutsideSettlements = false,
            SmithingStaminaRecoveryMultiplier = 0f,
            MaximumLootersMultiplier = 0f,
            LooterPartySizeMultiplier = 0f,
            EnableHeroExecutions = true,
            EnablePlayerClanMemberExecutions = false,
            EnablePlayerExecutions = false,
            ShowPlayerNameplates = false,
            PlayerWoundedBattleEntry = false,
            CoopClansEnabled = false,
            VoiceEnabled = false,
            BlockAiWarDeclarationsOnOfflinePlayers = false,
            BlockAiDiplomacyOnOfflinePlayers = false,
            ClansAfterKingdomDestruction = ClansAfterKingdomDestructionMode.Vanilla,
            PreferredBattleHosts = new List<string>(),
        });

        private static void AssertAllOptionsOff(ModOptions copy)
        {
            Assert.False(copy.FastForwardEnabled);
            Assert.False(copy.AutoPauseEnabled);
            Assert.False(copy.AllowClientTimeControls);
            Assert.False(copy.MapClickChangesTime);
            Assert.False(copy.ClientsCanUseCheats);
            Assert.False(copy.GoldFoodInfluenceChangeInSettlements);
            Assert.Equal(GoldFoodChangeMode.Disabled, copy.GoldFoodInfluenceChangeInBattles);
            Assert.False(copy.GoldFoodInfluenceChangeForDisconnectedPlayers);
            Assert.Equal(0, copy.PlayerBattleAiJoinWindowHours);
            Assert.Equal(0, copy.PostBattleAiAmnestySeconds);
            Assert.Equal(0, copy.KingdomDecisionVoteTimeoutSeconds);
            Assert.False(copy.SpeedLimitWhilePlayersInBattle);
            Assert.False(copy.EnsureUnaffiliatedWanderers);
            Assert.Equal(0, copy.WandererLimit);
            Assert.Equal(0, copy.SpawnRateWanderers);
            Assert.False(copy.WandererLimitScalesWithPlayers);
            Assert.Equal(0, copy.PlayerKingdomClanTierRequired);
            Assert.False(copy.SmithingStaminaRecoveryOutsideSettlements);
            Assert.Equal(0f, copy.SmithingStaminaRecoveryMultiplier);
            Assert.Equal(0f, copy.MaximumLootersMultiplier);
            Assert.Equal(0f, copy.LooterPartySizeMultiplier);
            Assert.True(copy.EnableHeroExecutions);
            Assert.False(copy.EnablePlayerClanMemberExecutions);
            Assert.False(copy.EnablePlayerExecutions);
            Assert.False(copy.ShowPlayerNameplates);
            Assert.False(copy.PlayerWoundedBattleEntry);
            Assert.False(copy.CoopClansEnabled);
            Assert.False(copy.VoiceEnabled);
            Assert.False(copy.BlockAiWarDeclarationsOnOfflinePlayers);
            Assert.False(copy.BlockAiDiplomacyOnOfflinePlayers);
            Assert.Equal(ClansAfterKingdomDestructionMode.Vanilla, copy.ClansAfterKingdomDestruction);
            // An empty list is not sent, so it arrives null; readers treat null as empty.
            Assert.True(copy.PreferredBattleHosts is null or { Count: 0 });
        }

        private static T RoundTrip<T>(T original)
        {
            using var stream = new MemoryStream();
            Serializer.Serialize(stream, original);
            stream.Position = 0;
            return Serializer.Deserialize<T>(stream);
        }

        private static T RoundTrip<T>(T original, RuntimeTypeModel model)
        {
            using var stream = new MemoryStream();
            model.Serialize(stream, original);
            stream.Position = 0;
            return (T)model.Deserialize(stream, value: null, typeof(T));
        }
    }
}
