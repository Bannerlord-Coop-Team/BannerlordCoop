using GameInterface.Services.Inventory.Data;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Data;
using GameInterface.Services.MapEvents.Messages.Conversation;
using GameInterface.Services.MapEvents.PlayerPartyInteractions;
using GameInterface.Services.TroopRosters.Data;
using ProtoBuf.Meta;
using System.IO;
using Xunit;
using GameInterface.Services.Clans.Data;

namespace GameInterface.Tests.Serialization;

public class NetworkPlayerPartyInteractionSerializationTest
{
    [Fact]
    public void HostileEncounterStarted_RoundTrip_PreservesFields()
    {
        var original = new NetworkPlayerPartyHostileEncounterStarted(
            "session-1",
            "attacker-party",
            "defender-party",
            "map-event-1");

        var result = RoundTrip(original);

        Assert.Equal(original.SessionId, result.SessionId);
        Assert.Equal(original.AttackerPartyId, result.AttackerPartyId);
        Assert.Equal(original.DefenderPartyId, result.DefenderPartyId);
        Assert.Equal(original.MapEventId, result.MapEventId);
    }

    [Fact]
    public void Started_RoundTrip_PreservesFields()
    {
        var original = new NetworkPlayerPartyInteractionStarted(
            "session-1",
            "initiator-party",
            "responder-party",
            "Initiator",
            "Responder");

        var result = RoundTrip(original);

        Assert.Equal(original.SessionId, result.SessionId);
        Assert.Equal(original.InitiatorPartyId, result.InitiatorPartyId);
        Assert.Equal(original.ResponderPartyId, result.ResponderPartyId);
        Assert.Equal(original.InitiatorName, result.InitiatorName);
        Assert.Equal(original.ResponderName, result.ResponderName);
    }

    [Fact]
    public void State_RoundTrip_PreservesFields()
    {
        var original = new NetworkPlayerPartyInteractionState(
            "session-1",
            "party-1",
            "party-2",
            "Other",
            PlayerPartyInteractionPhase.ProposalPending,
            PlayerPartyInteractionProposal.Trade,
            new[] { PlayerPartyInteractionOption.AcceptProposal, PlayerPartyInteractionOption.DeclineProposal },
            isInitiator: false,
            mercenaryAwardMultiplier: 12,
            initiatorAcceptedTrade: true,
            responderAcceptedTrade: false,
            enabledOptions: new[] { PlayerPartyInteractionOption.AcceptProposal },
            isHostile: true,
            mercenaryUnavailableReason: PlayerPartyInteractionMercenaryUnavailableReason.InitiatorClanTierTooLow,
            clanJoinUnavailableReason: ClanJoinUnavailableReason.IncompatibleWars,
            practiceBattleRefusal: PracticeBattleRefusal.AtWar);

        var result = RoundTrip(original);

        Assert.Equal(original.SessionId, result.SessionId);
        Assert.Equal(original.PartyId, result.PartyId);
        Assert.Equal(original.OtherPartyId, result.OtherPartyId);
        Assert.Equal(original.OtherPlayerName, result.OtherPlayerName);
        Assert.Equal(original.Phase, result.Phase);
        Assert.Equal(original.Proposal, result.Proposal);
        Assert.Equal(original.Options, result.Options);
        Assert.Equal(original.EnabledOptions, result.EnabledOptions);
        Assert.Equal(original.IsInitiator, result.IsInitiator);
        Assert.Equal(original.InitiatorAcceptedTrade, result.InitiatorAcceptedTrade);
        Assert.Equal(original.ResponderAcceptedTrade, result.ResponderAcceptedTrade);
        Assert.Equal(original.IsHostile, result.IsHostile);
        Assert.Equal(original.MercenaryAwardMultiplier, result.MercenaryAwardMultiplier);
        Assert.Equal(original.MercenaryUnavailableReason, result.MercenaryUnavailableReason);
        Assert.Equal(original.ClanJoinUnavailableReason, result.ClanJoinUnavailableReason);
        Assert.Equal(original.PracticeBattleRefusal, result.PracticeBattleRefusal);
    }

    [Theory]
    [InlineData(PlayerPartyInteractionOption.TradeProposal)]
    [InlineData(PlayerPartyInteractionOption.Mercenary)]
    [InlineData(PlayerPartyInteractionOption.ConfirmMercenary)]
    [InlineData(PlayerPartyInteractionOption.CancelMercenary)]
    [InlineData(PlayerPartyInteractionOption.LeaveClan)]
    [InlineData(PlayerPartyInteractionOption.RemoveFromClan)]
    [InlineData(PlayerPartyInteractionOption.ProposeMarriage)]
    [InlineData(PlayerPartyInteractionOption.PatrilinealMarriage)]
    [InlineData(PlayerPartyInteractionOption.MatrilinealMarriage)]
    [InlineData(PlayerPartyInteractionOption.CancelMarriage)]
    public void SubmitOption_RoundTrip_PreservesFields(PlayerPartyInteractionOption option)
    {
        var original = new NetworkSubmitPlayerPartyInteractionOption(
            "session-1",
            option,
            "party-1");

        var result = RoundTrip(original);

        Assert.Equal(original.SessionId, result.SessionId);
        Assert.Equal(original.Option, result.Option);
        Assert.Equal(original.PartyId, result.PartyId);
    }

    [Theory]
    [InlineData(PlayerPartyInteractionOutcomeType.TradeAccepted)]
    [InlineData(PlayerPartyInteractionOutcomeType.MercenaryAccepted)]
    [InlineData(PlayerPartyInteractionOutcomeType.MercenaryDeclined)]
    [InlineData(PlayerPartyInteractionOutcomeType.ClanLeft)]
    [InlineData(PlayerPartyInteractionOutcomeType.ClanMemberRemoved)]
    [InlineData(PlayerPartyInteractionOutcomeType.MarriageAccepted)]
    [InlineData(PlayerPartyInteractionOutcomeType.MarriageDeclined)]
    [InlineData(PlayerPartyInteractionOutcomeType.PracticeBattleAccepted)]
    [InlineData(PlayerPartyInteractionOutcomeType.PracticeBattleDeclined)]
    [InlineData(PlayerPartyInteractionOutcomeType.PracticeBattleUnavailable)]
    public void Ended_RoundTrip_PreservesFields(PlayerPartyInteractionOutcomeType outcome)
    {
        var original = new NetworkPlayerPartyInteractionEnded(
            "session-1",
            "initiator-party",
            "responder-party",
            outcome);

        var result = RoundTrip(original);

        Assert.Equal(original.SessionId, result.SessionId);
        Assert.Equal(original.InitiatorPartyId, result.InitiatorPartyId);
        Assert.Equal(original.ResponderPartyId, result.ResponderPartyId);
        Assert.Equal(original.OutcomeType, result.OutcomeType);
    }

    [Fact]
    public void Ended_RoundTrip_PreservesTradeRefusedReason()
    {
        var original = new NetworkPlayerPartyInteractionEnded(
            "session-1",
            "initiator-party",
            "responder-party",
            PlayerPartyInteractionOutcomeType.TradeDeclined,
            PlayerPartyTradeRefusedReason.BloodFeudEnded);

        var result = RoundTrip(original);

        Assert.Equal(PlayerPartyTradeRefusedReason.BloodFeudEnded, result.TradeRefusedReason);
    }

    [Fact]
    public void Denied_RoundTrip_PreservesReason()
    {
        var original = new NetworkPlayerPartyInteractionDenied(PlayerPartyInteractionDeniedReason.Hostile);

        var result = RoundTrip(original);

        Assert.Equal(original.Reason, result.Reason);
    }

    [Fact]
    public void TradeOffer_RoundTrip_PreservesFields()
    {
        var original = new NetworkPlayerPartyTradeOfferUpdated(
            "session-1",
            "party-1",
            new[] { new ItemRosterElementData(new ItemObjectData("item-1", null, itemModifierNull: true), 2) },
            new[] { new TroopRosterElementData(1, 3, 1, 4) },
            offeredGold: 25,
            offeredFiefs: new[] { "fief-1" },
            offeredPrisoners: new[] { new TroopRosterElementData(2, 1, 0, 0) },
            offeredPeace: true,
            offeredMarriages: new[] { new PlayerPartyMarriageOfferData("hero-1", "spouse-1") },
            offeredBloodFeudSettlement: true,
            offeredShips: new[] { "ship-1" });

        var result = RoundTrip(original);

        Assert.Equal(original.SessionId, result.SessionId);
        Assert.Equal(original.PartyId, result.PartyId);
        Assert.Single(result.OfferedItems);
        Assert.Equal("item-1", result.OfferedItems[0].ItemObjectData.ItemObjectId);
        Assert.Single(result.OfferedTroops);
        Assert.Equal(1u, result.OfferedTroops[0].CharacterId);
        Assert.Equal(25, result.OfferedGold);
        Assert.Single(result.OfferedFiefs);
        Assert.Equal("fief-1", result.OfferedFiefs[0]);
        Assert.Single(result.OfferedPrisoners);
        Assert.Equal(2u, result.OfferedPrisoners[0].CharacterId);
        Assert.True(result.OfferedPeace);
        Assert.Single(result.OfferedMarriages);
        Assert.Equal("hero-1", result.OfferedMarriages[0].HeroId);
        Assert.Equal("spouse-1", result.OfferedMarriages[0].SpouseId);
        Assert.True(result.OfferedBloodFeudSettlement);
        Assert.Equal("ship-1", Assert.Single(result.OfferedShips));
    }

    [Fact]
    public void TradeAccept_RoundTrip_PreservesFields()
    {
        var original = new NetworkPlayerPartyTradeAcceptChanged("session-1", accepted: true);

        var result = RoundTrip(original);

        Assert.Equal(original.SessionId, result.SessionId);
        Assert.Equal(original.Accepted, result.Accepted);
    }

    private static T RoundTrip<T>(T original)
    {
        byte[] bytes;
        using (var ms = new MemoryStream())
        {
            RuntimeTypeModel.Default.Serialize(ms, original);
            bytes = ms.ToArray();
        }

        Assert.NotEmpty(bytes);

        using (var ms = new MemoryStream(bytes))
        {
            return (T)RuntimeTypeModel.Default.Deserialize(ms, null, typeof(T));
        }
    }
}
