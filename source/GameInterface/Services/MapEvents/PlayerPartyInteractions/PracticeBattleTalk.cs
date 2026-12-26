using Common.Logging;
using Common.Network;
using GameInterface.Services.MapEvents.Messages.Conversation;
using GameInterface.Services.ObjectManager;
using Serilog;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MapEvents.PlayerPartyInteractions;

/// <summary>[Server, game thread] The practice battle two players agree on in their talk.</summary>
internal interface IPracticeBattleTalk
{
    /// <summary>Why the two players of the talk can't start a practice battle now.</summary>
    PracticeBattleRefusal GetRefusal(PlayerPartyInteractionSession session);

    /// <summary>Starts the accepted battle and tells both players how their talk ended.</summary>
    void Start(PlayerPartyInteractionSession session);
}

/// <inheritdoc cref="IPracticeBattleTalk"/>
internal sealed class PracticeBattleTalk : IPracticeBattleTalk
{
    private static readonly ILogger Logger = LogManager.GetLogger<PracticeBattleTalk>();

    private readonly IObjectManager objectManager;
    private readonly INetwork network;
    private readonly IPracticeBattleService practiceBattleService;

    public PracticeBattleTalk(IObjectManager objectManager, INetwork network, IPracticeBattleService practiceBattleService)
    {
        this.objectManager = objectManager;
        this.network = network;
        this.practiceBattleService = practiceBattleService;
    }

    public PracticeBattleRefusal GetRefusal(PlayerPartyInteractionSession session)
        => TryGetParties(session, out var initiatorParty, out var responderParty)
            ? practiceBattleService.GetStartRefusal(initiatorParty, responderParty)
            : PracticeBattleRefusal.Unavailable;

    public void Start(PlayerPartyInteractionSession session)
    {
        // Created before the outcome is sent, so a failed start is reported as unavailable.
        string mapEventId = null;
        try
        {
            if (TryGetParties(session, out var initiatorParty, out var responderParty))
                mapEventId = practiceBattleService.Start(initiatorParty, responderParty);
        }
        finally
        {
            // Also after an exception, because the session is gone and both players still wait in the talk.
            network.SendAll(new NetworkPlayerPartyInteractionEnded(
                session.SessionId,
                session.InitiatorPartyId,
                session.ResponderPartyId,
                mapEventId != null
                    ? PlayerPartyInteractionOutcomeType.PracticeBattleAccepted
                    : PlayerPartyInteractionOutcomeType.PracticeBattleUnavailable));
        }

        if (mapEventId == null)
        {
            Logger.Warning("Unable to start player-party practice battle. SessionId={SessionId}", session.SessionId);
            return;
        }

        network.SendAll(new NetworkPlayerPartyHostileEncounterStarted(
            session.SessionId, session.InitiatorPartyId, session.ResponderPartyId, mapEventId));
    }

    private bool TryGetParties(PlayerPartyInteractionSession session, out PartyBase initiatorParty, out PartyBase responderParty)
    {
        responderParty = null;
        return objectManager.TryGetObjectWithLogging(session.InitiatorPartyId, out initiatorParty) &&
               objectManager.TryGetObjectWithLogging(session.ResponderPartyId, out responderParty);
    }
}
