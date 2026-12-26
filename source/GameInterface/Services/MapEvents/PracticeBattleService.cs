using Common.Logging;
using GameInterface.Services.ObjectManager;
using Serilog;
using System;
using System.Linq;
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
    private readonly IPracticeBattleRegistry practiceBattleRegistry;
    private readonly IPracticeBattleHealth practiceBattleHealth;

    public PracticeBattleService(
        IObjectManager objectManager,
        IPracticeBattleRules practiceBattleRules,
        IFieldBattleFactory battleFactory,
        IPracticeBattleRegistry practiceBattleRegistry,
        IPracticeBattleHealth practiceBattleHealth)
    {
        this.objectManager = objectManager;
        this.practiceBattleRules = practiceBattleRules;
        this.battleFactory = battleFactory;
        this.practiceBattleRegistry = practiceBattleRegistry;
        this.practiceBattleHealth = practiceBattleHealth;
    }

    public string Start(PartyBase initiatorParty, PartyBase responderParty)
    {
        try
        {
            if (practiceBattleRules.GetRefusalBeforeFactoryChecks(initiatorParty, responderParty) != PracticeBattleRefusal.None) return null;

            // Marked before its parties join, so its join refusals and the reinforcement check apply from its start.
            var battle = battleFactory.Create(initiatorParty, responderParty, practiceBattleRegistry.Mark);
            if (battle == null) return null;

            // A battle that failed to commit has no id and is already torn down. Finalizing it too would never return, because
            // its sides still list parties that are no longer in it.
            if (!objectManager.TryGetIdWithLogging(battle, out var mapEventId)) return null;

            return mapEventId;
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
            foreach (var party in PracticeBattleRules.WithAttachedParties(initiatorParty)
                         .Concat(PracticeBattleRules.WithAttachedParties(responderParty)))
            {
                if (party.MapEventSide == null) practiceBattleHealth.Forget(party);
            }
        }
    }
}
