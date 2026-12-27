using Common.Logging;
using GameInterface.Services.MapEvents.Initialization;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.PartyBases.Extensions;
using Serilog;
using System;
using System.Linq;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MapEvents;

/// <summary>Starts practice battles.</summary>
internal interface IPracticeBattleService
{
    /// <summary>[Server, game thread] Creates and marks the battle. Returns its id, or null when no battle is left behind. An
    /// exception on the way is logged and counts as such a failed start.</summary>
    string Start(PartyBase initiatorParty, PartyBase responderParty);
}

/// <inheritdoc cref="IPracticeBattleService"/>
internal sealed class PracticeBattleService : IPracticeBattleService
{
    private static readonly ILogger Logger = LogManager.GetLogger<PracticeBattleService>();

    private readonly IObjectManager objectManager;
    private readonly IPracticeBattleRules practiceBattleRules;
    private readonly IFieldBattleFactory battleFactory;
    private readonly IMapEventInitializationBarrier initializationBarrier;
    private readonly IPracticeBattleRegistry practiceBattleRegistry;
    private readonly IPracticeBattleHealth practiceBattleHealth;

    public PracticeBattleService(
        IObjectManager objectManager,
        IPracticeBattleRules practiceBattleRules,
        IFieldBattleFactory battleFactory,
        IMapEventInitializationBarrier initializationBarrier,
        IPracticeBattleRegistry practiceBattleRegistry,
        IPracticeBattleHealth practiceBattleHealth)
    {
        this.objectManager = objectManager;
        this.practiceBattleRules = practiceBattleRules;
        this.battleFactory = battleFactory;
        this.initializationBarrier = initializationBarrier;
        this.practiceBattleRegistry = practiceBattleRegistry;
        this.practiceBattleHealth = practiceBattleHealth;
    }

    public string Start(PartyBase initiatorParty, PartyBase responderParty)
    {
        try
        {
            var refusal = practiceBattleRules.GetStartRefusal(initiatorParty, responderParty);
            if (refusal != PracticeBattleRefusal.None)
            {
                Logger.Information("No practice battle between {Initiator} and {Responder}: {Refusal}",
                    initiatorParty.MobileParty.StringId, responderParty.MobileParty.StringId, refusal);
                return null;
            }

            var battle = battleFactory.Create(initiatorParty, responderParty, MarkRegistered);
            if (battle == null) return null;

            // A battle that failed to commit is already torn down. Finalizing it too would never return, because its sides still
            // list parties that are no longer in it.
            if (!initializationBarrier.IsCommitted(battle)) return null;

            return objectManager.TryGetIdWithLogging(battle, out var mapEventId) ? mapEventId : null;
        }
        catch (Exception e)
        {
            Logger.Error(e, "Could not start a practice battle between {Initiator} and {Responder}",
                initiatorParty.MobileParty.StringId, responderParty.MobileParty.StringId);
            return null;
        }
        finally
        {
            // A failed start lets its parties go without the normal removal, which would have ended their records.
            foreach (var party in initiatorParty.WithAttachedParties().Concat(responderParty.WithAttachedParties()))
            {
                if (party.MapEventSide == null) practiceBattleHealth.Forget(party);
            }
        }
    }

    // Before its parties join, so its join refusals and the reinforcement check apply from its start.
    private void MarkRegistered(MapEvent battle)
    {
        // Nothing would commit or tear down a battle whose registration failed, so its parties could never leave it.
        if (!initializationBarrier.IsPending(battle)) throw new InvalidOperationException("The battle could not be registered");

        practiceBattleRegistry.Mark(battle);
    }
}
