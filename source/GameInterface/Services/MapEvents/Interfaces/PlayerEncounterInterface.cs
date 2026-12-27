using Common;
using Common.Logging;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.SiegeEvents.Interfaces;
using Serilog;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;

namespace GameInterface.Services.MapEvents.Interfaces;

public interface IPlayerEncounterInterface : IGameAbstraction
{
    public void UpdateInternalAfterBattle(PlayerEncounter playerEncounter);
    public void ReleaseHeroesWithoutConversation(PlayerEncounter playerEncounter);

    /// <summary>[Game thread] Whether this client sits in the encounter meeting menu with its conversation open.</summary>
    public bool IsEncounterMeetingConversationOpen();

    /// <summary>
    /// [Game thread] Ends the open encounter meeting conversation as the player's answer does, so vanilla moves on to the battle;
    /// false with the reason when no such conversation is open.
    /// </summary>
    public bool TryCompleteEncounterMeeting(out string failure);

    /// <summary>[Game thread] Whether the player's encounter is about this battle.</summary>
    public bool IsCurrentBattle(MapEvent mapEvent);

    /// <summary>[Game thread] Opens the owner's encounter meeting for a replicated map event.</summary>
    public void OpenEncounterMeeting(MapEvent battle, PartyBase otherParty);

    /// <summary>[Game thread] Gives this client the encounter of a battle the server put its party in, unless it has it already.</summary>
    public void InitializePlayerEncounter(MapEvent battle);
}

/// <summary>Runs vanilla <see cref="PlayerEncounter"/> steps on this machine for the co-op encounter flow.</summary>
public class PlayerEncounterInterface : IPlayerEncounterInterface
{
    private static readonly ILogger Logger = LogManager.GetLogger<PlayerEncounterInterface>();

    // The menu vanilla's encounter shows while its pre-battle conversation runs.
    private const string EncounterMeetingMenuId = "encounter_meeting";

    private readonly ISiegeEventInterface siegeEventInterface;

    public PlayerEncounterInterface(ISiegeEventInterface siegeEventInterface)
    {
        this.siegeEventInterface = siegeEventInterface;
    }

    public bool IsCurrentBattle(MapEvent mapEvent) => PlayerEncounter.Battle == mapEvent;

    public void UpdateInternalAfterBattle(PlayerEncounter playerEncounter)
    {
        GameThread.RunSafe(() =>
        {
            playerEncounter._stateHandled = false;
            while (!playerEncounter._stateHandled)
            {
                if (PlayerEncounter.Current._leaveEncounter)
                {
                    playerEncounter._stateHandled = true;
                    break;
                }

                switch (playerEncounter.EncounterState)
                {
                    case PlayerEncounterState.PlayerVictory:
                        playerEncounter.DoPlayerVictory();
                        break;
                    case PlayerEncounterState.PlayerTotalDefeat: // Player defeats handled elsewhere
                        playerEncounter.EncounterState = PlayerEncounterState.End;
                        break;
                    case PlayerEncounterState.CaptureHeroes:
                        playerEncounter.DoCaptureHeroes();
                        break;
                    case PlayerEncounterState.FreeHeroes:
                        playerEncounter.DoFreeOrCapturePrisonerHeroes();
                        break;
                    case PlayerEncounterState.LootParty:
                        playerEncounter.DoLootMembersAndPrisonersOfParty();
                        break;
                    case PlayerEncounterState.LootInventory:
                        playerEncounter.DoLootInventory();
                        break;
                    case PlayerEncounterState.LootShips:
                        playerEncounter.DoLootShips();
                        break;
                    case PlayerEncounterState.End:
                        EndPlayerEncounter(playerEncounter);
                        break;
                    default:
                        // Begin/Wait and any future states are not after-battle work. Yield until the
                        // next campaign tick instead of spinning forever when no player map event exists.
                        playerEncounter._stateHandled = true;
                        break;
                }
            }
        });
    }

    public void ReleaseHeroesWithoutConversation(PlayerEncounter playerEncounter)
    {
        if (playerEncounter._capturedAlreadyPrisonerHeroes == null)
        {
            playerEncounter._capturedAlreadyPrisonerHeroes = playerEncounter.RosterToReceiveLootMembers
                .RemoveIf(element => element.Character.IsHero &&
                                     element.Character.HeroObject.PartyBelongedToAsPrisoner != PartyBase.MainParty)
                .ToList();
        }

        var releasable = playerEncounter._capturedAlreadyPrisonerHeroes
            .Where(candidate =>
                candidate.Character?.HeroObject is Hero hero &&
                hero.IsPrisoner &&
                hero.PartyBelongedToAsPrisoner != PartyBase.MainParty &&
                ShouldReleaseWithoutConversation(hero, Clan.PlayerClan))
            .ToList();

        foreach (var element in releasable)
        {
            var hero = element.Character.HeroObject;

            // Dequeue first so a failed release cannot reopen the conversation either.
            playerEncounter._capturedAlreadyPrisonerHeroes.Remove(element);
            Logger.Information("Releasing {HeroId} of clan {ClanId} after battle without a conversation",
                hero.StringId, hero.Clan?.StringId);
            EndCaptivityAction.ApplyByReleasedAfterBattle(hero);
        }
    }

    public bool IsEncounterMeetingConversationOpen() =>
        Campaign.Current?.CurrentMenuContext?.GameMenu?.StringId == EncounterMeetingMenuId
        && Campaign.Current.ConversationManager.IsConversationInProgress;

    public bool TryCompleteEncounterMeeting(out string failure)
    {
        failure = null;
        if (Campaign.Current?.CurrentMenuContext?.GameMenu?.StringId != EncounterMeetingMenuId)
        {
            failure = "The encounter meeting is not active.";
            return false;
        }

        if (!Campaign.Current.ConversationManager.IsConversationInProgress)
        {
            failure = "The encounter conversation is not active.";
            return false;
        }

        Campaign.Current.ConversationManager.EndConversation();
        return true;
    }

    public void InitializePlayerEncounter(MapEvent battle)
    {
        if (PlayerEncounter.Battle == battle)
            return;

        PlayerEncounter.Start();
        var encounter = PlayerEncounter.Current;
        var playerSide = battle.PlayerSide;
        var opponentSide = playerSide.GetOppositeSide();
        var opponentParty = playerSide == BattleSideEnum.Attacker
            ? battle.DefenderSide.LeaderParty
            : battle.AttackerSide.LeaderParty;

        // The server already assigned map-event membership; restore this client's joined-battle context.
        encounter._attackerParty = playerSide == BattleSideEnum.Attacker ? PartyBase.MainParty : opponentParty;
        encounter._defenderParty = playerSide == BattleSideEnum.Defender ? PartyBase.MainParty : opponentParty;
        encounter._encounteredParty = opponentParty;
        encounter._mapEvent = battle;
        encounter.PlayerSide = playerSide;
        encounter.OpponentSide = opponentSide;
        encounter.EncounterSettlementAux = battle.MapEventSettlement;
        encounter.PlayerPartyInitialStrength = PartyBase.MainParty.CalculateCurrentStrength();
        encounter.IsJoinedBattle = true;
    }

    public void OpenEncounterMeeting(MapEvent battle, PartyBase otherParty)
    {
        if (battle == null || battle.IsFinalized || MobileParty.MainParty.MapEvent != battle)
        {
            Logger.Warning("Cannot open encounter meeting for {party}: map event {battle} is missing, finalized or no longer contains the player party",
                otherParty, battle);
            return;
        }

        using (new Common.Util.AllowedThread())
        {
            PlayerEncounterExtensions.ReplaceEncounterFor(battle);
            PlayerEncounter.Init();
            var leader = ConversationHelper.GetConversationCharacterPartyLeader(otherParty);
            var player = new ConversationCharacterData(CharacterObject.PlayerCharacter, PartyBase.MainParty, noHorse: true);
            var other = new ConversationCharacterData(leader, otherParty, noHorse: true);
            GameMenu.ActivateGameMenu(EncounterMeetingMenuId);
            CampaignMapConversation.OpenConversation(player, other);
        }
    }

    internal static bool ShouldReleaseWithoutConversation(Hero hero, Clan localPlayerClan)
    {
        if (hero == null) return false;

        if (hero.Clan != null && hero.Clan != localPlayerClan && hero.IsPlayerHero())
            return true;

        // Native only has a free prisoner line for the local clan's companions.
        return hero.CompanionOf != null && hero.CompanionOf != localPlayerClan;
    }

    private void EndPlayerEncounter(PlayerEncounter playerEncounter)
    {
        playerEncounter._stateHandled = true;

        // a won siege's leader gets the aftermath choice and an army member the leader's pick, like vanilla DoEnd
        // (#3903); this finishes the encounter itself, otherwise the stale assault menu stays up with only Leave
        if (siegeEventInterface?.TryRouteToAftermath(playerEncounter._mapEvent) == true)
            return;

        PlayerEncounter.Finish(true);
    }
}
