using Common.Logging;
using Common.Messaging;
using GameInterface.Extentions;
using GameInterface.Services.Companions.Messages;
using GameInterface.Services.MapEvents;
using GameInterface.Services.Missions;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.PartyBases.Extensions;
using GameInterface.Services.Players;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using static TaleWorlds.CampaignSystem.CampaignBehaviors.CompanionGrievanceBehavior;

namespace GameInterface.Services.Companions.Interfaces;

public interface ICompanionGrievanceBehaviorInterface : IGameAbstraction
{
    /// <summary>
    /// [Server]
    /// Server component of CompanionGrievanceBehavior.OnHourlyTick
    /// </summary>
    void OnHourlyTick();

    /// <summary>
    /// [Client]
    /// Client component of CompanionGrievanceBehavior.OnHourlyTick
    /// </summary>
    bool TryOpenConversation(Grievance grievance);

    /// <summary>
    /// [Server]
    /// Handle response from client when conversation successfully opens in TryOpenConversation
    /// </summary>
    void SetClientConversationActive(Hero playerHero, bool isActive);

    /// <summary>
    /// [Server]
    /// Replacement for CompanionGrievanceBehavior.OnVillageRaided
    /// </summary>
    void OnVillageRaided(Village village);

    /// <summary>
    /// [Server]
    /// Replacement for CompanionGrievanceBehavior.OnPlayerDesertedBattle
    /// </summary>
    void OnPlayerDesertedBattle(Hero playerHero);

    /// <summary>
    /// [Server]
    /// Replacement for CompanionGrievanceBehavior.OnDailyTick
    /// </summary>
    void OnDailyTick();

    /// <summary>
    /// [Server]
    /// Replacement for CompanionGrievanceBehavior.companion_grievance_accepted_consequence
    /// </summary>
    void CompanionGrievanceAcceptedConsequence(Hero playerHero, string playerHeroId);

    /// <summary>
    /// [Server]
    /// Replacement for CompanionGrievanceBehavior.companion_grievance_consequence
    /// </summary>
    void CompanionGrievanceConsequence(Hero playerHero, string playerHeroId);

    /// <summary>
    /// [Server]
    /// Replacement for CompanionGrievanceBehavior.companion_grievance_rejected_consequence
    /// </summary>
    void CompanionGrievanceRejectedConsequence(Hero playerHero, string playerHeroId);

    /// <summary>
    /// [Client]
    /// Final part of dialogue consequences used to clear current grievance locally
    /// </summary>
    void ClearCurrentGrievance();

    /// <summary>
    /// [Server/Client]
    /// Used to get vanilla's behavior to access its methods and fields
    /// </summary>
    bool TryGetCompanionGrievanceBehavior(out CompanionGrievanceBehavior companionGrievanceBehavior);
}

// TODO: Handling for a companion that gets transferred as part of joining another player's clan
internal class CompanionGrievanceBehaviorInterface : ICompanionGrievanceBehaviorInterface
{
    private static readonly ILogger Logger = LogManager.GetLogger<CompanionGrievanceBehaviorInterface>();
    private readonly IObjectManager objectManager;
    private readonly IMessageBroker messageBroker;
    private readonly IPlayerManager playerManager;
    private readonly ISessionCompanionPlayerDataInterface sessionCompanionPlayerDataInterface;
    private readonly ConversationPartyTracker conversationPartyTracker;
    private readonly IMissionMembershipRegistry missionMembershipRegistry;

    // [Server] Dictionary<playerHero, Tuple<CompanionGrievance, HeldPartyId>>.
    // HeldPartyId is the party put in an own-party conversation once the client opens the dialogue, and null until then.
    private readonly Dictionary<Hero, Tuple<Grievance, string>> pendingConversations = new();

    public CompanionGrievanceBehaviorInterface(
        IObjectManager objectManager,
        IMessageBroker messageBroker,
        IPlayerManager playerManager,
        ISessionCompanionPlayerDataInterface sessionCompanionPlayerDataInterface,
        ConversationPartyTracker conversationPartyTracker,
        IMissionMembershipRegistry missionMembershipRegistry = null)
    {
        this.objectManager = objectManager;
        this.messageBroker = messageBroker;
        this.playerManager = playerManager;
        this.sessionCompanionPlayerDataInterface = sessionCompanionPlayerDataInterface;
        this.conversationPartyTracker = conversationPartyTracker;
        this.missionMembershipRegistry = missionMembershipRegistry;
    }

    public void OnHourlyTick()
    {
        foreach (var playerHero in Campaign.Current.CampaignObjectManager.GetPlayerHeroes())
        {
            if (playerManager.IsOwnerOfHeroDisconnected(playerHero))
            {
                // Hold pending conversations until this player re-joins.
                SetClientConversationActive(playerHero, false);
                continue;
            }

            // Coop specific to clean up pending/open conversations
            if (pendingConversations.TryGetValue(playerHero, out var pendingConversation))
            {
                if (pendingConversation.Item1.GrievingHero.PartyBelongedTo != playerHero.PartyBelongedTo)
                {
                    EndPendingConversation(playerHero);
                    continue;
                }
                if (pendingConversation.Item2 == null && AvailableForGrievanceConversation(playerHero))
                {
                    // Send message to client to try to re-open the conversation that didn't open previously
                    messageBroker.Publish(this, new OpenGrievanceConversation(playerHero, pendingConversation.Item1));
                }
                continue;
            }

            if (!objectManager.TryGetIdWithLogging(playerHero, out var playerHeroId)) continue;
            if (!AvailableForGrievanceConversation(playerHero)) continue;

            if (!sessionCompanionPlayerDataInterface.TryGetHeroGrievances(playerHeroId, out var heroGrievances)) continue;

            foreach (KeyValuePair<Hero, Grievance> heroGrievance in heroGrievances)
            {
                var grievance = heroGrievance.Value;
                if (grievance.GrievingHero.PartyBelongedTo == playerHero.PartyBelongedTo && grievance.HaveGrievance)
                {
                    sessionCompanionPlayerDataInterface.SetCurrentGrievance(playerHeroId, grievance);

                    // Send message to client to try open a conversation and add to pending conversations
                    messageBroker.Publish(this, new OpenGrievanceConversation(playerHero, grievance));

                    // Record the pending conversation. No party is held until the client replies saying the conversation has opened
                    pendingConversations.Add(playerHero, new(grievance, null));

                    // Aren't read client side, safe to just set on the server here
                    grievance.HaveGrievance = false;
                    grievance.NextGrievanceTime = CampaignTime.DaysFromNow(4 + MBRandom.RandomInt(4));
                    sessionCompanionPlayerDataInterface.UpdateGrievance(playerHeroId, grievance);
                    break;
                }
            }
        }
    }

    public bool TryOpenConversation(Grievance grievance)
    {
        if (GameStateManager.Current.ActiveState is not MapState) return false;
        if (PlayerEncounter.Current != null) return false;
        if (!TryGetCompanionGrievanceBehavior(out var companionGrievanceBehavior)) return false;

        companionGrievanceBehavior._currentGrievance = grievance;

        var playerCharacterData = new ConversationCharacterData(Hero.MainHero.CharacterObject, MobileParty.MainParty.Party, false, false, false, false, false, false);
        var conversationPartnerData = new ConversationCharacterData(grievance.GrievingHero.CharacterObject, null, false, false, false, false, false, false);
        CampaignMapConversation.OpenConversation(playerCharacterData, conversationPartnerData);

        return true;
    }

    public void SetClientConversationActive(Hero playerHero, bool isActive)
    {
        if (!pendingConversations.TryGetValue(playerHero, out var pendingConversation)) return;
        if ((pendingConversation.Item2 != null) == isActive) return;

        string heldPartyId = null;
        if (isActive)
        {
            if (!objectManager.TryGetIdWithLogging(playerHero.PartyBelongedTo?.Party, out heldPartyId)) return;

            conversationPartyTracker.BeginOwnPartyConversation(heldPartyId);
        }
        else
        {
            conversationPartyTracker.EndOwnPartyConversation(pendingConversation.Item2);
        }

        pendingConversations[playerHero] = new(pendingConversation.Item1, heldPartyId);
    }

    public void OnVillageRaided(Village village)
    {
        PartyBase defenderParty = village.Settlement.Party;
        if (defenderParty?.MapEvent == null) return;

        using IEnumerator<PartyBase> involvedPartiesEnumerator = defenderParty.MapEvent.InvolvedParties.GetEnumerator();

        while (involvedPartiesEnumerator.MoveNext())
        {
            var potentialPlayerParty = involvedPartiesEnumerator.Current;
            if (potentialPlayerParty.IsPlayerParty())
            {
                DecideCompanionGrievances(potentialPlayerParty.LeaderHero, GrievanceType.VillageRaided);
            }
        }
    }

    public void OnPlayerDesertedBattle(Hero playerHero)
    {
        DecideCompanionGrievances(playerHero, GrievanceType.DesertedBattle);
    }

    public void OnDailyTick()
    {
        foreach (var playerHero in Campaign.Current.CampaignObjectManager.GetPlayerHeroes())
        {
            if (!objectManager.TryGetIdWithLogging(playerHero, out var playerHeroId)) continue;

            if (playerHero.PartyBelongedTo?.Party.IsStarving == true && playerHero.IsPartyLeader)
            {
                DecideCompanionGrievances(playerHero, GrievanceType.Starvation);
            }
            if (playerHero.PartyBelongedTo?.HasUnpaidWages > 0f && playerHero.IsPartyLeader)
            {
                DecideCompanionGrievances(playerHero, GrievanceType.NoWage);
            }

            if (!sessionCompanionPlayerDataInterface.TryGetHeroGrievances(playerHeroId, out var heroGrievances)) continue;

            foreach (KeyValuePair<Hero, Grievance> heroGrievance in heroGrievances)
            {
                Grievance grievance = heroGrievance.Value;
                if (grievance.NextGrievanceTime.ElapsedDaysUntilNow >= 56f)
                {
                    grievance.HasBeenSettled = false;
                    grievance.Count = 0;
                    sessionCompanionPlayerDataInterface.UpdateGrievance(playerHeroId, grievance);
                }
            }
        }
    }

    private void DecideCompanionGrievances(Hero playerHero, GrievanceType eventType)
    {
        // Companions can only have grievances with a clan leader who is a party leader.
        if (!playerHero.IsClanLeader || !playerHero.IsPartyLeader) return;

        if (!TryGetCompanionGrievanceBehavior(out var companionGrievanceBehavior)) return;
        if (!objectManager.TryGetIdWithLogging(playerHero, out var playerHeroId)) return;

        var nextGrievableTimeForComplaintType = sessionCompanionPlayerDataInterface.GetNextGrievableTimeForComplaintType(playerHeroId, eventType);
        if (nextGrievableTimeForComplaintType.IsFuture || playerHero.PartyBelongedTo?.IsCurrentlyAtSea == true) return;

        foreach (Hero hero in playerHero.CompanionsInParty)
        {
            if (!sessionCompanionPlayerDataInterface.TryGetHeroGrievances(playerHeroId, out var heroGrievances)) continue;

            heroGrievances.TryGetValue(hero, out var grievance);

            if (grievance == null)
            {
                GrievanceType grievanceTypeForCompanion = companionGrievanceBehavior.GetGrievanceTypeForCompanion(hero, eventType);
                if (grievanceTypeForCompanion != GrievanceType.Invalid)
                {
                    grievance = new Grievance(hero, CampaignTime.Now, grievanceTypeForCompanion);

                    sessionCompanionPlayerDataInterface.AddHeroGrievance(playerHeroId, grievance);
                    sessionCompanionPlayerDataInterface.SetNextGrievableTimeForComplaintType(playerHeroId, eventType, CampaignTime.DaysFromNow(4f));
                    break;
                }
            }
            if (grievance != null && grievance.TypeOfGrievance == eventType && !grievance.HaveGrievance && grievance.NextGrievanceTime.IsPast)
            {
                grievance.HaveGrievance = true;
                sessionCompanionPlayerDataInterface.SetNextGrievableTimeForComplaintType(playerHeroId, eventType, CampaignTime.DaysFromNow(4f));
                grievance.Count++;
                sessionCompanionPlayerDataInterface.UpdateGrievance(playerHeroId, grievance);
                break;
            }
        }
    }

    public void CompanionGrievanceAcceptedConsequence(Hero playerHero, string playerHeroId)
    {
        EndPendingConversation(playerHero);

        if (!sessionCompanionPlayerDataInterface.TryGetHeroGrievances(playerHeroId, out var heroGrievances)) return;
        if (!sessionCompanionPlayerDataInterface.TryGetCurrentGrievance(playerHeroId, out var currentGrievance)) return;

        var grievance = heroGrievances.FirstOrDefault(t => t.Key == currentGrievance.GrievingHero).Value;
        if (grievance != null)
        {
            grievance.HasBeenSettled = true;
            sessionCompanionPlayerDataInterface.UpdateGrievance(playerHeroId, grievance);
            if (grievance.Count <= 1)
            {
                ChangeRelationAction.ApplyRelationChangeBetweenHeroes(playerHero, currentGrievance.GrievingHero, 10, true);
            }
        }
        sessionCompanionPlayerDataInterface.ClearCurrentGrievance(playerHero);
    }

    public void CompanionGrievanceConsequence(Hero playerHero, string playerHeroId)
    {
        EndPendingConversation(playerHero);

        if (!sessionCompanionPlayerDataInterface.TryGetCurrentGrievance(playerHeroId, out var currentGrievance)) return;

        if (currentGrievance.Count > 1)
        {
            int relationChange = currentGrievance.HasBeenSettled ? -5 : -2;
            ChangeRelationAction.ApplyRelationChangeBetweenHeroes(playerHero, currentGrievance.GrievingHero, relationChange, true);
        }
        sessionCompanionPlayerDataInterface.ClearCurrentGrievance(playerHero);
    }

    public void CompanionGrievanceRejectedConsequence(Hero playerHero, string playerHeroId)
    {
        EndPendingConversation(playerHero);

        if (!sessionCompanionPlayerDataInterface.TryGetCurrentGrievance(playerHeroId, out var currentGrievance)) return;

        ChangeRelationAction.ApplyRelationChangeBetweenHeroes(playerHero, currentGrievance.GrievingHero, -15, true);
        sessionCompanionPlayerDataInterface.ClearCurrentGrievance(playerHero);
    }

    public void ClearCurrentGrievance()
    {
        if (!TryGetCompanionGrievanceBehavior(out var companionGrievanceBehavior)) return;

        companionGrievanceBehavior._currentGrievance = null;
    }

    private bool AvailableForGrievanceConversation(Hero playerHero)
    {
        // Companions can only have grievances with a clan leader who is a party leader.
        if (!playerHero.IsClanLeader || !playerHero.IsPartyLeader) return false;

        var playerParty = playerHero.PartyBelongedTo;
        if (playerParty == null) return false;

        if (!PlayerManager.TryGetControlledObjectInfo(playerHero, out var controlledObject)) return false;

        // Players involved in a battle aren't available
        if (playerParty.MapEvent != null || playerParty.SiegeEvent != null) return false;

        // Players at sea aren't available according to vanilla code
        if (playerParty.IsCurrentlyAtSea) return false;

        // Players already in a map conversation aren't available
        if (!objectManager.TryGetIdWithLogging(playerParty.Party, out var playerPartyId)) return false;
        if (conversationPartyTracker.IsPlayerInConversation(playerPartyId)) return false;

        // Players in a mission aren't available
        return missionMembershipRegistry?.IsControllerInMission(controlledObject.ObjectControllerId) != true;
    }

    private void EndPendingConversation(Hero playerHero)
    {
        if (!pendingConversations.TryGetValue(playerHero, out var pendingConversation)) return;

        pendingConversations.Remove(playerHero);
        conversationPartyTracker.EndOwnPartyConversation(pendingConversation.Item2);
    }

    public bool TryGetCompanionGrievanceBehavior(out CompanionGrievanceBehavior companionGrievanceBehavior)
    {
        companionGrievanceBehavior = Campaign.Current?.GetCampaignBehavior<CompanionGrievanceBehavior>();
        if (companionGrievanceBehavior != null) return true;

        Logger.Debug("Skipping companion grievance update because the campaign behavior is unavailable");
        return false;
    }
}