using Common.Util;
using E2E.Tests.Environment.Instance;
using GameInterface.Configuration;
using GameInterface.Services.MapEvents.Messages.Conversation;
using GameInterface.Services.MapEvents.PlayerPartyInteractions;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Villages.Interfaces;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using Xunit.Abstractions;
using GameInterface.Services.Clans.Data;
using TaleWorlds.ObjectSystem;

namespace E2E.Tests.Services.MapEvents;

/// <summary>Checks clan, mercenary and vassal proposals between players.</summary>
public class PlayerPartyServiceTests : PlayerPartyInteractionTestBase
{
    public PlayerPartyServiceTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void OfferServices_WithNoEnabledServiceOptions_ShowsDisabledOptionsAndCanEndInteraction()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        var responderClanLeaderId = TestEnvironment.CreateRegisteredObject<Hero>();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(responderClanLeaderId, out var responderClanLeader));

            responderClanLeader.Clan = responderParty.LeaderHero.Clan;
            responderParty.LeaderHero.Clan.SetLeader(responderClanLeader);
        });

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);

        Assert.Contains(PlayerPartyInteractionOption.OfferServices, initialState.Options);
        Assert.Contains(PlayerPartyInteractionOption.JoinClan, initialState.Options);
        Assert.Contains(PlayerPartyInteractionOption.Vassal, initialState.Options);
        Assert.DoesNotContain(PlayerPartyInteractionOption.JoinClan, initialState.EnabledOptions);
        Assert.DoesNotContain(PlayerPartyInteractionOption.Vassal, initialState.EnabledOptions);
        Assert.DoesNotContain(PlayerPartyInteractionOption.Mercenary, initialState.EnabledOptions);
        Assert.Equal(PlayerPartyInteractionVassalUnavailableReason.TargetIsNotKingdomLeader, initialState.VassalUnavailableReason);
        Assert.Equal(ClanJoinUnavailableReason.TargetIsNotClanLeader, initialState.ClanJoinUnavailableReason);
        Assert.Equal(PlayerPartyInteractionMercenaryUnavailableReason.InitiatorClanTierTooLow, initialState.MercenaryUnavailableReason);

        Server.NetworkSentMessages.Clear();
        client1.NetworkSentMessages.Clear();
        OpenServiceOptions(client1, initialState);

        Assert.Empty(client1.NetworkSentMessages.GetMessages<NetworkSubmitPlayerPartyInteractionOption>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>());
        client1.Call(() =>
        {
            Assert.Equal(PlayerPartyInteractionPhase.OfferServices, PlayerPartyInteractionDialogState.Phase);
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Leave));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Leave));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.JoinClan));
            Assert.False(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.JoinClan));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Vassal));
            Assert.False(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Vassal));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Mercenary));
            Assert.False(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Mercenary));
        });

        Server.NetworkSentMessages.Clear();
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.Leave);

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.Left, ended.OutcomeType);
    }

    [Fact]
    public void OfferServices_WithClanLeader_ShowsJoinClanEnabledAndNevermind()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);

        Server.NetworkSentMessages.Clear();
        client1.NetworkSentMessages.Clear();
        OpenServiceOptions(client1, initialState);

        Assert.Empty(client1.NetworkSentMessages.GetMessages<NetworkSubmitPlayerPartyInteractionOption>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>());
        client1.Call(() =>
        {
            Assert.Equal(PlayerPartyInteractionPhase.OfferServices, PlayerPartyInteractionDialogState.Phase);
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.JoinClan));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.JoinClan));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Vassal));
            Assert.False(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Vassal));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Mercenary));
            Assert.False(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Mercenary));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Leave));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Leave));
        });
    }

    [Fact]
    public void OfferServices_WithTierOneClanAndKingdomLeader_DisablesVassal()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 1);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);
        Assert.Equal(PlayerPartyInteractionVassalUnavailableReason.InitiatorClanTierTooLow, initialState.VassalUnavailableReason);

        OpenServiceOptions(client1, initialState);

        client1.Call(() =>
        {
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.JoinClan));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.JoinClan));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Leave));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Leave));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Vassal));
            Assert.False(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Vassal, out var explanation));
            Assert.Equal("Your clan must be at least tier 2 to swear allegiance.", explanation.ToString());
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Mercenary));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Mercenary));
        });
    }

    [Fact]
    public void OfferServices_WithTierZeroClan_DisablesMercenary()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 0);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);
        Assert.Equal(PlayerPartyInteractionMercenaryUnavailableReason.InitiatorClanTierTooLow, initialState.MercenaryUnavailableReason);

        OpenServiceOptions(client1, initialState);

        client1.Call(() =>
        {
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.JoinClan));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.JoinClan));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Leave));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Leave));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Vassal));
            Assert.False(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Vassal, out var explanation));
            Assert.Equal("Your clan must be at least tier 2 to swear allegiance.", explanation.ToString());
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Mercenary));
            Assert.False(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Mercenary, out var explanation1));
            Assert.Equal("Your clan must be at least tier 1 to join as mercenary.", explanation1.ToString());
        });
    }

    [Fact]
    public void OfferServices_WithStrongWar_DisablesMercenary()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 2);
        var enemyKingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();
        var enemyPartyId = TestEnvironment.CreateRegisteredObject<PartyBase>();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Kingdom>(enemyKingdomId, out var enemyKingdom));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(enemyPartyId, out var enemyParty));

            enemyParty.LeaderHero.Clan.Kingdom = enemyKingdom;
            enemyKingdom.Id = new MBGUID(2);
            initiatorParty.LeaderHero.Clan.Id = new MBGUID(3);

            AccessTools.Property(typeof(Clan), "CurrentTotalStrength").SetValue(enemyParty.LeaderHero.Clan, 1000);
            Assert.Equal(1000, enemyKingdom.CurrentTotalStrength);
            Assert.Equal(0, responderParty.LeaderHero.Clan.Kingdom.CurrentTotalStrength);
            Assert.True(enemyKingdom.CurrentTotalStrength > Campaign.Current.Models.DiplomacyModel.GetStrengthThresholdForNonMutualWarsToBeIgnoredToJoinKingdom(responderParty.LeaderHero.Clan.Kingdom));

            FactionManager.DeclareWar(enemyKingdom, initiatorParty.LeaderHero.Clan);
            Assert.True(enemyKingdom.IsAtWarWith(initiatorParty.LeaderHero.Clan));
            Assert.True(initiatorParty.LeaderHero.Clan.MapFaction.IsAtWarWith(enemyKingdom));

            Campaign.Current.Kingdoms.Add(enemyKingdom);
            VillageHostileFactionStanceHelper.ApplyWarStance(enemyKingdom, initiatorParty.LeaderHero.Clan);
            Assert.Contains(enemyKingdom, Kingdom.All);
        });

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);
        Assert.Equal(PlayerPartyInteractionMercenaryUnavailableReason.IncompatibleWars, initialState.MercenaryUnavailableReason);
        OpenServiceOptions(client1, initialState);

        client1.Call(() =>
        {
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.JoinClan));
            Assert.False(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.JoinClan));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Leave));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Leave));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Vassal));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Vassal));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Mercenary));
            Assert.False(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Mercenary, out var explanation1));
            Assert.Equal("You are at war with a faction the other player's kingdom is not at war with.", explanation1.ToString());
        });
    }

    [Fact]
    public void OfferServices_WithWeakWar_EnablesMercenary()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 2);
        var enemyKingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();
        var enemyPartyId = TestEnvironment.CreateRegisteredObject<PartyBase>();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Kingdom>(enemyKingdomId, out var enemyKingdom));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(enemyPartyId, out var enemyParty));

            // Manually set the id property since this never happens KingdomCreator,
            // else the GetStance lookup fails since it orders the faction based on id.
            enemyParty.LeaderHero.Clan.Kingdom = enemyKingdom;
            enemyKingdom.Id = new MBGUID(2);
            initiatorParty.LeaderHero.Clan.Id = new MBGUID(3);

            AccessTools.Property(typeof(Clan), "CurrentTotalStrength").SetValue(enemyParty.LeaderHero.Clan, 10);
            AccessTools.Property(typeof(Clan), "CurrentTotalStrength").SetValue(responderParty.LeaderHero.Clan, 500);
            Assert.Equal(10, enemyKingdom.CurrentTotalStrength);
            Assert.Equal(500, responderParty.LeaderHero.Clan.Kingdom.CurrentTotalStrength);
            Assert.True(enemyKingdom.CurrentTotalStrength < Campaign.Current.Models.DiplomacyModel.GetStrengthThresholdForNonMutualWarsToBeIgnoredToJoinKingdom(responderParty.LeaderHero.Clan.Kingdom));

            FactionManager.DeclareWar(enemyKingdom, initiatorParty.LeaderHero.Clan);
            Assert.True(enemyKingdom.IsAtWarWith(initiatorParty.LeaderHero.Clan));
            Assert.True(initiatorParty.LeaderHero.Clan.MapFaction.IsAtWarWith(enemyKingdom));

            Campaign.Current.Kingdoms.Add(enemyKingdom);
            VillageHostileFactionStanceHelper.ApplyWarStance(enemyKingdom, initiatorParty.LeaderHero.Clan);
            Assert.Contains(enemyKingdom, Kingdom.All);
        });

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);
        Assert.Equal(PlayerPartyInteractionMercenaryUnavailableReason.None, initialState.MercenaryUnavailableReason);
        OpenServiceOptions(client1, initialState);

        client1.Call(() =>
        {
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.JoinClan));
            Assert.False(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.JoinClan));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Leave));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Leave));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Vassal));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Vassal));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Mercenary));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Mercenary));
        });
    }

    [Fact]
    public void MercenaryServiceProposal_AcceptedByKingdomLeader_JoinsKingdomMercenaryOnAllInstances()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 2);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.Null(initiatorParty.LeaderHero.Clan.Kingdom);
        });

        OpenServiceOptions(client1, initialState);
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.Mercenary);
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.ConfirmMercenary);
        Server.NetworkSentMessages.Clear();
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.MercenaryAccepted, ended.OutcomeType);

        foreach (var instance in new[] { Server, client1, client2 })
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
                Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));

                var initiatorClan = initiatorParty.LeaderHero.Clan;
                var responderKingdom = responderParty.LeaderHero.Clan.Kingdom;

                Assert.Same(responderKingdom, initiatorClan.Kingdom);
                Assert.Contains(initiatorClan, responderKingdom.Clans);
                Assert.True(initiatorClan.IsUnderMercenaryService);
            });
        }
    }

    // The kingdom has one clan, its ruler's, and the limit is one. Mercenaries only meet the limit when counted.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OfferServices_KingdomAtMaxClans_DisablesVassalAndACountedMercenary(bool countMercenaries)
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 2);
        var previousOptions = ModConfigProvider.ModOptions;
        ModConfigProvider.ModOptions = new ModOptions(new ModOptionsData { MaxClansPerKingdom = 1, MaxClansPerKingdomCountsMercenaries = countMercenaries });
        try
        {
            RequestInteraction(client1, initiatorPartyId, responderPartyId);
            var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
            var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
                s.SessionId == sessionId &&
                s.PartyId == initiatorPartyId &&
                s.Phase == PlayerPartyInteractionPhase.InitialOptions);
            OpenServiceOptions(client1, initialState);

            const string fullText = "That kingdom already has the most clans this server allows (1).";
            client1.Call(() =>
            {
                Assert.False(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Vassal, out var vassalExplanation));
                Assert.Equal(fullText, vassalExplanation.ToString());
                Assert.Equal(!countMercenaries, PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Mercenary, out var mercenaryExplanation));
                if (countMercenaries)
                    Assert.Equal(fullText, mercenaryExplanation.ToString());
            });
        }
        finally
        {
            ModConfigProvider.ModOptions = previousOptions;
        }
    }

    [Fact]
    public void MercenarySelected_ShowsConfirmPromptAndDoesNotNotifyResponder()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 2);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);

        OpenServiceOptions(client1, initialState);
        Server.NetworkSentMessages.Clear();
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.Mercenary);

        var confirmState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.MercenaryConfirm);
        Assert.Equal(PlayerPartyInteractionProposal.Mercenary, confirmState.Proposal);
        Assert.Equal(
            new[]
            {
            PlayerPartyInteractionOption.ConfirmMercenary,
            PlayerPartyInteractionOption.CancelMercenary
            },
            confirmState.Options);

        // Responder must not learn about the proposal until the initiator actually confirms.
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Where(s =>
            s.PartyId == responderPartyId &&
            s.Phase == PlayerPartyInteractionPhase.ProposalPending));

        client1.Call(() =>
        {
            Assert.Equal(PlayerPartyInteractionPhase.MercenaryConfirm, PlayerPartyInteractionDialogState.Phase);
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.ConfirmMercenary));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.CancelMercenary));
            Assert.Contains("Do you accept these terms?", PlayerPartyInteractionDialogState.GetDialogText());
        });
    }

    [Fact]
    public void MercenaryProposal_ResponderCannotAnswerBeforeInitiatorConfirms()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 2);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);

        OpenServiceOptions(client1, initialState);
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.Mercenary);

        Server.NetworkSentMessages.Clear();
        // Responder attempts to accept and decline before the initiator has confirmed the terms.
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.DeclineProposal);

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>());

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.Null(initiatorParty.LeaderHero.Clan.Kingdom);
            Assert.False(initiatorParty.LeaderHero.Clan.IsUnderMercenaryService);
        });

        // Session should still be alive and completable via the real flow.
        Server.NetworkSentMessages.Clear();
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.ConfirmMercenary);
        var proposalStates = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().ToArray();
        Assert.Contains(proposalStates, s =>
            s.PartyId == responderPartyId &&
            s.Phase == PlayerPartyInteractionPhase.ProposalPending &&
            s.Proposal == PlayerPartyInteractionProposal.Mercenary);

        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.MercenaryAccepted, ended.OutcomeType);
    }

    [Fact]
    public void MercenaryCancel_ReturnsToOfferServicesAndClearsProposal()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 2);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);

        OpenServiceOptions(client1, initialState);
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.Mercenary);

        Server.NetworkSentMessages.Clear();
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.CancelMercenary);

        var canceledState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.PartyId == initiatorPartyId);
        Assert.Equal(PlayerPartyInteractionPhase.OfferServices, canceledState.Phase);
        Assert.Equal(PlayerPartyInteractionProposal.None, canceledState.Proposal);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Where(s => s.PartyId == responderPartyId));

        // A stale accept sent after cancellation must not resurrect the proposal.
        Server.NetworkSentMessages.Clear();
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>());
    }

    [Fact]
    public void MercenaryConfirm_SubmittedTwice_DoesNotResendResponderProposal()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 2);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);

        OpenServiceOptions(client1, initialState);
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.Mercenary);
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.ConfirmMercenary);

        Server.NetworkSentMessages.Clear();
        SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.ConfirmMercenary);

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>());
    }

    [Fact]
    public void MercenaryProposal_DeclinedAfterConfirm_EndsWithoutJoiningKingdom()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 2);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);

        OpenServiceOptions(client1, initialState);
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.Mercenary);
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.ConfirmMercenary);

        Server.NetworkSentMessages.Clear();
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.DeclineProposal);

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.MercenaryDeclined, ended.OutcomeType);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.Null(initiatorParty.LeaderHero.Clan.Kingdom);
            Assert.False(initiatorParty.LeaderHero.Clan.IsUnderMercenaryService);
        });
    }

    [Fact]
    public void AcceptProposal_WithNoPendingProposal_IsIgnored()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;

        Server.NetworkSentMessages.Clear();
        // No proposal has been made yet, session.Proposal is still None.
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>());

        // Session should still be usable afterward.
        Server.NetworkSentMessages.Clear();
        SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.TradeProposal);
        Assert.Contains(
            Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>(),
            s => s.PartyId == responderPartyId && s.Phase == PlayerPartyInteractionPhase.ProposalPending);
    }

    [Fact]
    public void MercenaryAwardMultiplier_MatchesAcrossProposalAndAcceptance_WhenStateUnchanged()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 2);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);

        int expectedMultiplier = 0;
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));

            var initiatorClan = initiatorParty.LeaderHero.Clan;
            var targetKingdom = responderParty.LeaderHero.Clan.Kingdom;

            expectedMultiplier = Campaign.Current.Models.MinorFactionsModel.GetMercenaryAwardFactorToJoinKingdom(
                initiatorClan, targetKingdom, false);
            if (initiatorClan.IsUnderMercenaryService)
            {
                expectedMultiplier = expectedMultiplier * 3 / 2;
            }
        });

        // Multiplier shown at proposal time (session creation) matches the model's true value.
        Assert.Equal(expectedMultiplier, initialState.MercenaryAwardMultiplier);

        OpenServiceOptions(client1, initialState);
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.Mercenary);

        var confirmState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.MercenaryConfirm);
        // Multiplier shown in the confirm dialog is the same session-carried value.
        Assert.Equal(expectedMultiplier, confirmState.MercenaryAwardMultiplier);

        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.ConfirmMercenary);

        var responderProposalState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.PartyId == responderPartyId &&
            s.Phase == PlayerPartyInteractionPhase.ProposalPending);
        // Multiplier shown to the responder before they decide matches too.
        Assert.Equal(expectedMultiplier, responderProposalState.MercenaryAwardMultiplier);

        Server.NetworkSentMessages.Clear();
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.MercenaryAccepted, ended.OutcomeType);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            var initiatorClan = initiatorParty.LeaderHero.Clan;
            Assert.Equal(expectedMultiplier, initiatorClan.MercenaryAwardMultiplier);
        });
    }

    [Fact]
    public void MercenaryProposal_InitiatorLosesEligibilityBeforeAcceptance_AcceptDoesNotApplyJoin()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 2);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);

        OpenServiceOptions(client1, initialState);
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.Mercenary);
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.ConfirmMercenary);

        // Eligibility changes after confirmation but before the responder accepts;
        // ApplyMercenaryJoin's own re-check (initiatorClan.Tier < 1) must catch this.
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            initiatorParty.LeaderHero.Clan.Tier = 0;
        });

        Server.NetworkSentMessages.Clear();
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.MercenaryDeclined, ended.OutcomeType);

        // The outcome fires, but ApplyMercenaryJoin's guard should have blocked appliance
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.Null(initiatorParty.LeaderHero.Clan.Kingdom);
            Assert.False(initiatorParty.LeaderHero.Clan.IsUnderMercenaryService);
        });
    }

    [Fact]
    public void MercenaryProposal_InitiatorLosesEligibilityByNewWarBeforeAcceptance_AcceptDoesNotApplyJoin() ////
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 2);
        var enemyKingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();
        var enemyPartyId = TestEnvironment.CreateRegisteredObject<PartyBase>();

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);

        OpenServiceOptions(client1, initialState);
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.Mercenary);
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.ConfirmMercenary);

        // Eligibility changes after confirmation but before the responder accepts;
        // ApplyMercenaryJoin's own re-check must catch this.
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Kingdom>(enemyKingdomId, out var enemyKingdom));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(enemyPartyId, out var enemyParty));

            enemyParty.LeaderHero.Clan.Kingdom = enemyKingdom;
            enemyKingdom.Id = new MBGUID(2);
            initiatorParty.LeaderHero.Clan.Id = new MBGUID(3);
            AccessTools.Property(typeof(Clan), "CurrentTotalStrength").SetValue(enemyParty.LeaderHero.Clan, 1000);
            Assert.Equal(1000, enemyKingdom.CurrentTotalStrength);
            Assert.Equal(0, responderParty.LeaderHero.Clan.Kingdom.CurrentTotalStrength);
            Assert.True(enemyKingdom.CurrentTotalStrength > Campaign.Current.Models.DiplomacyModel.GetStrengthThresholdForNonMutualWarsToBeIgnoredToJoinKingdom(responderParty.LeaderHero.Clan.Kingdom));

            FactionManager.DeclareWar(enemyKingdom, initiatorParty.LeaderHero.Clan);
            Assert.True(enemyKingdom.IsAtWarWith(initiatorParty.LeaderHero.Clan));
            Assert.True(initiatorParty.LeaderHero.Clan.MapFaction.IsAtWarWith(enemyKingdom));

            Campaign.Current.Kingdoms.Add(enemyKingdom);
            Assert.Contains(enemyKingdom, Kingdom.All);
        });
        Server.NetworkSentMessages.Clear();
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.MercenaryDeclined, ended.OutcomeType);

        // The outcome fires, but ApplyMercenaryJoin's guard should have blocked appliance
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.Null(initiatorParty.LeaderHero.Clan.Kingdom);
            Assert.False(initiatorParty.LeaderHero.Clan.IsUnderMercenaryService);
        });
    }

    [Fact]
    public void VassalProposalAsMercenary_AcceptedByKingdomLeader_JoinsKingdomOnAllInstances()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeaderAndInitiatorParty(initiatorPartyId, responderPartyId, initiatorClanTier: 2);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.NotNull(initiatorParty.LeaderHero.Clan.Kingdom);
        });

        OpenServiceOptions(client1, initialState);
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.Vassal);
        Server.NetworkSentMessages.Clear();
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.VassalAccepted, ended.OutcomeType);

        foreach (var instance in new[] { Server, client1, client2 })
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
                Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));

                var initiatorClan = initiatorParty.LeaderHero.Clan;
                var responderKingdom = responderParty.LeaderHero.Clan.Kingdom;

                Assert.Same(responderKingdom, initiatorClan.Kingdom);
                Assert.Contains(initiatorClan, responderKingdom.Clans);
                Assert.False(initiatorClan.IsUnderMercenaryService);
            });
        }
    }

    [Fact]
    public void VassalProposalAsMercenaryFromDifferentKingdom_AcceptedByKingdomLeader_JoinsKingdomOnAllInstances()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeaderAndInitiatorPartyAsDifferentMercenaryKingdom(initiatorPartyId, responderPartyId, initiatorClanTier: 2);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.NotNull(initiatorParty.LeaderHero.Clan.Kingdom);
        });

        OpenServiceOptions(client1, initialState);
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.Vassal);
        Server.NetworkSentMessages.Clear();
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.VassalAccepted, ended.OutcomeType);

        foreach (var instance in new[] { Server, client1, client2 })
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
                Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));

                var initiatorClan = initiatorParty.LeaderHero.Clan;
                var responderKingdom = responderParty.LeaderHero.Clan.Kingdom;

                Assert.Same(responderKingdom, initiatorClan.Kingdom);
                Assert.Contains(initiatorClan, responderKingdom.Clans);
                Assert.False(initiatorClan.IsUnderMercenaryService);
            });
        }
    }

    [Fact]
    public void OfferServices_WithEligibleClanAndKingdomLeader_EnablesVassal()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 2);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);

        Assert.Contains(PlayerPartyInteractionOption.Vassal, initialState.Options);
        Assert.Contains(PlayerPartyInteractionOption.Vassal, initialState.EnabledOptions);

        OpenServiceOptions(client1, initialState);

        client1.Call(() =>
        {
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.JoinClan));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.JoinClan));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Leave));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Leave));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Vassal));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Vassal));
            Assert.True(PlayerPartyInteractionDialogState.HasOption(PlayerPartyInteractionOption.Mercenary));
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Mercenary));
        });
    }

    [Fact]
    public void ClanServiceProposal_Disabled_DoesNotSubmitOrJoinResponderClan()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            initiatorParty.LeaderHero.Clan._fiefsCache.Add(ObjectHelper.SkipConstructor<Town>());
        });

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);

        OpenServiceOptions(client1, initialState);

        Server.NetworkSentMessages.Clear();
        client1.NetworkSentMessages.Clear();
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.JoinClan);

        Assert.Empty(client1.NetworkSentMessages.GetMessages<NetworkSubmitPlayerPartyInteractionOption>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>());

        SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.JoinClan);

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>());
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));

            Assert.NotEqual(responderParty.LeaderHero.Clan, initiatorParty.LeaderHero.Clan);
            Assert.NotEqual(responderParty.LeaderHero.Clan, initiatorParty.MobileParty.ActualClan);
        });
    }

    [Fact]
    public void OfferServices_SameClan_IsHidden()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        AssignSameClan(initiatorPartyId, responderPartyId);

        RequestInteraction(client1, initiatorPartyId, responderPartyId);

        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>()
            .Single(state => state.Phase == PlayerPartyInteractionPhase.InitialOptions);
        Assert.DoesNotContain(PlayerPartyInteractionOption.OfferServices, initialState.Options);
        Assert.DoesNotContain(PlayerPartyInteractionOption.JoinClan, initialState.EnabledOptions);
        Assert.Contains(PlayerPartyInteractionOption.TradeProposal, initialState.EnabledOptions);
    }

    [Fact]
    public void OfferServices_CoopClanLeader_AllowsVassalServiceButDisablesJoiningClan()
    {
        var (client1, _, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 2);
        var (memberId, _) = CreatePlayerHeroParty("PlayerThree");
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(memberId, out var member));
            member.Clan = initiatorParty.LeaderHero.Clan;
        });

        RequestInteraction(client1, initiatorPartyId, responderPartyId);

        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>()
            .Single(state => state.Phase == PlayerPartyInteractionPhase.InitialOptions);
        Assert.Contains(PlayerPartyInteractionOption.OfferServices, initialState.Options);
        Assert.Contains(PlayerPartyInteractionOption.OfferServices, initialState.EnabledOptions);
        Assert.DoesNotContain(PlayerPartyInteractionOption.JoinClan, initialState.EnabledOptions);
        Assert.Contains(PlayerPartyInteractionOption.Vassal, initialState.EnabledOptions);
        Assert.Equal(ClanJoinUnavailableReason.OtherPlayersInClan, initialState.ClanJoinUnavailableReason);

        client1.Call(() => WithGlobalStrings(() =>
        {
            PlayerPartyInteractionDialogState.Apply(initialState);

            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.OfferServices));
            PlayerPartyInteractionDialogState.ShowServiceOptions();
            Assert.Equal(PlayerPartyInteractionPhase.OfferServices, PlayerPartyInteractionDialogState.Phase);
            Assert.True(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.Vassal));
            Assert.False(PlayerPartyInteractionDialogState.IsOptionEnabled(PlayerPartyInteractionOption.JoinClan, out var explanation));
            Assert.Equal("You cannot join another clan while other players belong to your clan.", explanation.ToString());
        }));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ClanServiceProposal_BecomesIneligible_IsRejected(bool beforeProposal)
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>()
            .Single(state => state.Phase == PlayerPartyInteractionPhase.InitialOptions);
        Assert.Contains(PlayerPartyInteractionOption.JoinClan, initialState.EnabledOptions);

        if (!beforeProposal)
            SubmitOption(client1, initialState.SessionId, initiatorPartyId, PlayerPartyInteractionOption.JoinClan);

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            initiatorParty.LeaderHero.Clan._fiefsCache.Add(ObjectHelper.SkipConstructor<Town>());
        });
        Server.NetworkSentMessages.Clear();

        if (beforeProposal)
            SubmitOption(client1, initialState.SessionId, initiatorPartyId, PlayerPartyInteractionOption.JoinClan);
        else
            SubmitOption(client2, initialState.SessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);

        var ended = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>());
        Assert.Equal(PlayerPartyInteractionOutcomeType.Rejected, ended.OutcomeType);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.NotEqual(responderParty.LeaderHero.Clan, initiatorParty.LeaderHero.Clan);
        });
    }

    [Fact]
    public void ClanServiceProposal_Eligible_IsAccepted()
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            responderParty.LeaderHero.Clan._banner = new Banner();
        });
        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>()).SessionId;
        SubmitOption(client1, sessionId, initiatorPartyId, PlayerPartyInteractionOption.JoinClan);
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);

        var ended = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>());
        Assert.Equal(PlayerPartyInteractionOutcomeType.ClanJoinAccepted, ended.OutcomeType);
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
                Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
                Assert.Same(responderParty.LeaderHero.Clan, initiatorParty.LeaderHero.Clan);
                Assert.Same(responderParty.LeaderHero.Clan, initiatorParty.MobileParty.ActualClan);
            });
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VassalServiceProposal_AcceptedByKingdomLeader_JoinsKingdomOnAllInstances(bool coopClan)
    {
        var (client1, client2, initiatorPartyId, responderPartyId) = CreateTwoPlayerParties();
        SetupResponderKingdomLeader(initiatorPartyId, responderPartyId, initiatorClanTier: 2);

        string? coopMemberId = null;
        if (coopClan)
        {
            (coopMemberId, _) = CreatePlayerHeroParty("PlayerThree");
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
                Assert.True(Server.ObjectManager.TryGetObject<Hero>(coopMemberId, out var member));
                member.Clan = initiatorParty.LeaderHero.Clan;
            });
        }

        RequestInteraction(client1, initiatorPartyId, responderPartyId);
        var sessionId = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionStarted>().Single().SessionId;
        var initialState = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionState>().Single(s =>
            s.SessionId == sessionId &&
            s.PartyId == initiatorPartyId &&
            s.Phase == PlayerPartyInteractionPhase.InitialOptions);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.Null(initiatorParty.LeaderHero.Clan.Kingdom);
        });

        OpenServiceOptions(client1, initialState);
        SubmitCurrentDialogOption(client1, PlayerPartyInteractionOption.Vassal);
        Server.NetworkSentMessages.Clear();
        SubmitOption(client2, sessionId, responderPartyId, PlayerPartyInteractionOption.AcceptProposal);

        var ended = Server.NetworkSentMessages.GetMessages<NetworkPlayerPartyInteractionEnded>().Single();
        Assert.Equal(PlayerPartyInteractionOutcomeType.VassalAccepted, ended.OutcomeType);

        foreach (var instance in new[] { Server, client1, client2 })
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
                Assert.True(instance.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));

                var initiatorClan = initiatorParty.LeaderHero.Clan;
                var responderKingdom = responderParty.LeaderHero.Clan.Kingdom;

                Assert.Same(responderKingdom, initiatorClan.Kingdom);
                Assert.Contains(initiatorClan, responderKingdom.Clans);
                Assert.False(initiatorClan.IsUnderMercenaryService);
                Assert.Same(initiatorParty.LeaderHero, initiatorClan.Leader);
                if (coopMemberId != null)
                {
                    Assert.True(instance.ObjectManager.TryGetObject<Hero>(coopMemberId, out var member));
                    Assert.Same(initiatorClan, member.Clan);
                }
            });
        }
    }

    private void SubmitCurrentDialogOption(EnvironmentInstance client, PlayerPartyInteractionOption option)
    {
        client.Call(() => PlayerPartyInteractionDialogState.Submit(option));
    }

    private void SetupResponderKingdomLeader(string initiatorPartyId, string responderPartyId, int initiatorClanTier)
    {
        var kingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(Server.ObjectManager.TryGetObject<Kingdom>(kingdomId, out var kingdom));

            initiatorParty.LeaderHero.Clan.Tier = initiatorClanTier;
            responderParty.LeaderHero.Clan.Kingdom = kingdom;
            kingdom.RulingClan = responderParty.LeaderHero.Clan;
            Assert.True(responderParty.LeaderHero.IsKingdomLeader);
        });
    }

    private void SetupResponderKingdomLeaderAndInitiatorParty(string initiatorPartyId, string responderPartyId, int initiatorClanTier)
    {
        var kingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(Server.ObjectManager.TryGetObject<Kingdom>(kingdomId, out var kingdom));

            initiatorParty.LeaderHero.Clan.Tier = initiatorClanTier;
            responderParty.LeaderHero.Clan.Kingdom = kingdom;
            kingdom.RulingClan = responderParty.LeaderHero.Clan;
            Assert.True(responderParty.LeaderHero.IsKingdomLeader);
            ChangeKingdomAction.ApplyByJoinFactionAsMercenary(initiatorParty.LeaderHero.Clan, kingdom, default(CampaignTime), 50, true);
            Assert.True(initiatorParty.LeaderHero.Clan.IsUnderMercenaryService);
        });
    }

    private void SetupResponderKingdomLeaderAndInitiatorPartyAsDifferentMercenaryKingdom(string initiatorPartyId, string responderPartyId, int initiatorClanTier)
    {
        var kingdomId = TestEnvironment.CreateRegisteredObject<Kingdom>();
        var kingdomId2 = TestEnvironment.CreateRegisteredObject<Kingdom>();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(initiatorPartyId, out var initiatorParty));
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(responderPartyId, out var responderParty));
            Assert.True(Server.ObjectManager.TryGetObject<Kingdom>(kingdomId, out var kingdom));
            Assert.True(Server.ObjectManager.TryGetObject<Kingdom>(kingdomId2, out var kingdom2));

            initiatorParty.LeaderHero.Clan.Tier = initiatorClanTier;
            responderParty.LeaderHero.Clan.Kingdom = kingdom;
            kingdom.RulingClan = responderParty.LeaderHero.Clan;
            Assert.True(responderParty.LeaderHero.IsKingdomLeader);
            ChangeKingdomAction.ApplyByJoinFactionAsMercenary(initiatorParty.LeaderHero.Clan, kingdom2, default(CampaignTime), 50, true);
            Assert.True(initiatorParty.LeaderHero.Clan.IsUnderMercenaryService);
            Assert.NotEqual(initiatorParty.LeaderHero.Clan.Kingdom, responderParty.LeaderHero.Clan.Kingdom);
        });
    }
}
