using Common;
using Common.Logging;
using Common.Messaging;
using Common.Network;
using Common.Network.Coalescing;
using GameInterface.Services.Clans.Messages;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.MapEventParties;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Party.Messages;
using GameInterface.Services.Players;
using GameInterface.Services.TroopRosters.Interfaces;
using GameInterface.Services.TroopRosters.Messages;
using Helpers;
using LiteNetLib;
using Serilog;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using static GameInterface.Services.ObjectManager.ObjectManager;

namespace GameInterface.Services.Party.Handlers;

internal class PartyScreenHelperHandler : IHandler
{
    private static readonly ILogger logger = LogManager.GetLogger<PartyScreenHelperHandler>();

    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly INetwork network;
    private readonly ITroopRosterInterface troopRosterInterface;
    private readonly IPlayerManager playerManager;
    private readonly ISendCoalescer sendCoalescer;

    public PartyScreenHelperHandler(
        IMessageBroker messageBroker,
        IObjectManager objectManager,
        INetwork network,
        ITroopRosterInterface troopRosterInterface,
        IPlayerManager playerManager,
        ISendCoalescer sendCoalescer = null)
    {
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.network = network;
        this.troopRosterInterface = troopRosterInterface;
        this.playerManager = playerManager;
        this.sendCoalescer = sendCoalescer;
        messageBroker.Subscribe<NewClanPartyScreenClosed>(Handle_NewClanPartyScreenClosed);
        messageBroker.Subscribe<CreateClanPartyAfterScreenClose>(Handle_CreateClanPartyAfterScreenClose);
        messageBroker.Subscribe<GarrisonDonated>(Handle_GarrisonDonated);
        messageBroker.Subscribe<DonateToGarrison>(Handle_DonateToGarrison);
        messageBroker.Subscribe<GarrisonRosterOpened>(Handle_GarrisonRosterOpened);
        messageBroker.Subscribe<NetworkRequestGarrisonRosterXp>(Handle_NetworkRequestGarrisonRosterXp);
        messageBroker.Subscribe<GarrisonManaged>(Handle_GarrisonManaged);
        messageBroker.Subscribe<DoManageGarrison>(Handle_DoManageGarrison);
        messageBroker.Subscribe<PrisonersReleasedAndTaken>(Handle_PrisonersReleasedAndTaken);
        messageBroker.Subscribe<ReleaseAndTakePrisoners>(Handle_ReleaseAndTakePrisoners);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<NewClanPartyScreenClosed>(Handle_NewClanPartyScreenClosed);
        messageBroker.Unsubscribe<CreateClanPartyAfterScreenClose>(Handle_CreateClanPartyAfterScreenClose);
        messageBroker.Unsubscribe<GarrisonDonated>(Handle_GarrisonDonated);
        messageBroker.Unsubscribe<DonateToGarrison>(Handle_DonateToGarrison);
        messageBroker.Unsubscribe<GarrisonRosterOpened>(Handle_GarrisonRosterOpened);
        messageBroker.Unsubscribe<NetworkRequestGarrisonRosterXp>(Handle_NetworkRequestGarrisonRosterXp);
        messageBroker.Unsubscribe<GarrisonManaged>(Handle_GarrisonManaged);
        messageBroker.Unsubscribe<DoManageGarrison>(Handle_DoManageGarrison);
        messageBroker.Unsubscribe<PrisonersReleasedAndTaken>(Handle_PrisonersReleasedAndTaken);
        messageBroker.Unsubscribe<ReleaseAndTakePrisoners>(Handle_ReleaseAndTakePrisoners);
    }

    private void Handle_NewClanPartyScreenClosed(MessagePayload<NewClanPartyScreenClosed> obj)
    {
        if (!objectManager.TryGetIdWithLogging(obj.What.MainHero, out var mainHeroId)) return;
        if (!objectManager.TryGetIdWithLogging(obj.What.NewLeaderHero, out var newLeaderHeroId)) return;

        var leftMemberRosterData = troopRosterInterface.PackTroopRosterData(obj.What.LeftMemberRoster);
        var leftPrisonRosterData = troopRosterInterface.PackTroopRosterData(obj.What.LeftPrisonRoster);

        var message = new CreateClanPartyAfterScreenClose(
            mainHeroId,
            newLeaderHeroId,
            leftMemberRosterData,
            leftPrisonRosterData
        );
        network.SendAll(message);
    }

    private void Handle_CreateClanPartyAfterScreenClose(MessagePayload<CreateClanPartyAfterScreenClose> obj)
    {
        GameThread.RunSafe(() =>
        {
            if (!playerManager.IsSenderControllingHero(obj.Who, obj.What.MainHeroId)) return;
            if (!objectManager.TryGetObjectWithLogging<Hero>(obj.What.MainHeroId, out var mainHero)) return;
            if (!objectManager.TryGetObjectWithLogging<Hero>(obj.What.NewLeaderHeroId, out var newLeaderHero)) return;

            // Don't create a party for a hero a player controls.
            if (newLeaderHero.IsPlayerHero())
            {
                logger.Error($"Blocked clan party creation for player hero {newLeaderHero.Name}, {newLeaderHero.StringId}");
                return;
            }

            int partyGoldLowerThreshold = Campaign.Current.Models.ClanFinanceModel.PartyGoldLowerThreshold;
            if (newLeaderHero.Gold < partyGoldLowerThreshold)
            {
                GiveGoldAction.ApplyBetweenCharacters(mainHero, newLeaderHero, partyGoldLowerThreshold - newLeaderHero.Gold, false);
            }
            MobileParty mobileParty = MobilePartyHelper.CreateNewClanMobileParty(newLeaderHero, newLeaderHero.Clan);
            foreach (var troopRosterElement in troopRosterInterface.UnpackTroopRosterData(obj.What.LeftMemberRosterData))
            {
                if (troopRosterElement.Character != newLeaderHero.CharacterObject)
                {
                    mobileParty.MemberRoster.Add(troopRosterElement);
                    //rightOwnerParty.MemberRoster.AddToCounts(troopRosterElement.Character, -troopRosterElement.Number, false, -troopRosterElement.WoundedNumber, -troopRosterElement.Xp, true, -1);
                }
            }
            foreach (var troopRosterElement in troopRosterInterface.UnpackTroopRosterData(obj.What.LeftPrisonRosterData))
            {
                mobileParty.PrisonRoster.Add(troopRosterElement);
                //rightOwnerParty.PrisonRoster.AddToCounts(troopRosterElement2.Character, -troopRosterElement2.Number, false, -troopRosterElement2.WoundedNumber, -troopRosterElement2.Xp, true, -1);
            }

            // Flush troop roster to show actual member count on clients after refresh
            if (objectManager.TryGetHandle(mobileParty.MemberRoster, out var rosterId))
            {
                sendCoalescer?.FlushInstance(rosterId, network);
            }

            messageBroker.Publish(this, new ClanManagementChanged(mobileParty.ActualClan, ClanManagementRefresh.Parties | ClanManagementRefresh.Members));
        });
    }

    // Client side: sends the troops donated on the garrison screen to the server.
    private void Handle_GarrisonDonated(MessagePayload<GarrisonDonated> obj)
    {
        if (!objectManager.TryGetIdWithLogging(obj.What.CurrentSettlement, out var currentSettlementId)) return;
        var troops = new List<DonateTroop>();

        for (int i = 0; i < obj.What.LeftMemberRoster.Count; i++)
        {
            var element = obj.What.LeftMemberRoster.GetElementCopyAtIndex(i);

            if (!objectManager.TryGetIdWithLogging(element.Character, out var characterId))
                continue;

            troops.Add(new DonateTroop(
                characterId,
                element.Number));
        }

        // Done is allowed without moving any troops, nothing to send then
        if (troops.Count == 0) return;

        var message = new DonateToGarrison(currentSettlementId, troops);

        network.SendAll(message);
    }

    // Server side: adds the donated troops to the settlement's garrison, creating it if needed.
    private void Handle_DonateToGarrison(MessagePayload<DonateToGarrison> obj)
    {
        // protobuf drops an empty list so Troops arrives as null, the foreach below would NRE and kill the dedicated server
        if (obj.What.Troops == null || obj.What.Troops.Count == 0) return;
        if (!objectManager.TryGetObjectWithLogging<Settlement>(obj.What.CurrentSettlementId, out var currentSettlement)) return;

        GameThread.RunSafe(() =>
        {
            MobileParty garrisonParty = currentSettlement.Town.GarrisonParty;
            if (garrisonParty == null)
            {
                currentSettlement.AddGarrisonParty();
                garrisonParty = currentSettlement.Town.GarrisonParty;
            }
            foreach (var troop in obj.What.Troops)
            {
                if (!objectManager.TryGetObjectWithLogging<CharacterObject>(
                    troop.CharacterId,
                    out var character))
                    continue;

                garrisonParty.AddElementToMemberRoster(
                    character,
                    troop.Count,
                    false);

                if (character.IsHero)
                {
                    EnterSettlementAction.ApplyForCharacterOnly(
                        character.HeroObject,
                        currentSettlement);
                }
            }
        });
    }

    private IEnumerable<(uint CharacterId, int Xp)> GetRegularTroopXp(TroopRoster roster)
    {
        for (int i = 0; i < roster.Count; i++)
        {
            var element = roster.GetElementCopyAtIndex(i);
            if (element.Character.IsHero) continue;
            if (!objectManager.TryGetHandleWithLogging(element.Character, out var characterId)) continue;
            yield return (characterId, element.Xp);
        }
    }

    private void Handle_GarrisonRosterOpened(MessagePayload<GarrisonRosterOpened> obj)
    {
        var roster = obj.What.Roster;
        if (roster.Count == 0 || !objectManager.TryGetHandleWithLogging(roster, out var rosterId)) return;

        var xpByCharacter = new Dictionary<uint, int>(roster.Count);
        foreach (var (characterId, xp) in GetRegularTroopXp(roster))
            xpByCharacter[characterId] = xp;

        if (xpByCharacter.Count > 0)
            network.SendAll(new NetworkRequestGarrisonRosterXp(rosterId, xpByCharacter));
    }

    private void Handle_NetworkRequestGarrisonRosterXp(MessagePayload<NetworkRequestGarrisonRosterXp> obj)
    {
        var request = obj.What;
        if (obj.Who is not NetPeer peer || request.XpByCharacter == null) return;

        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObjectWithLogging<TroopRoster>(request.RosterId, out var roster)) return;

            // An earlier count change can carry xp. It must arrive before the absolute correction.
            sendCoalescer?.FlushInstance(request.RosterId, network);
            foreach (var (characterId, xp) in GetRegularTroopXp(roster))
            {
                if (!request.XpByCharacter.TryGetValue(characterId, out var clientXp) || clientXp == xp) continue;

                network.Send(peer, new NetworkTroopRosterElementBatch(request.RosterId, characterId,
                    new[] { TroopRosterElementOperation.SetXp(xp) }));
            }
        }, context: nameof(NetworkRequestGarrisonRosterXp));
    }

    private void Handle_GarrisonManaged(MessagePayload<GarrisonManaged> obj)
    {
        if (!objectManager.TryGetIdWithLogging(obj.What.CurrentSettlement, out var currentSettlementId)) return;
        if (!objectManager.TryGetIdWithLogging(obj.What.LeftMemberRoster, out var leftMemberRosterId)) return;
        if (!objectManager.TryGetIdWithLogging(obj.What.LeftPrisonerRoster, out var leftPrisonerRosterId)) return;

        var message = new DoManageGarrison(currentSettlementId, leftMemberRosterId, leftPrisonerRosterId);
        network.SendAll(message);
    }

    private void Handle_DoManageGarrison(MessagePayload<DoManageGarrison> obj)
    {
        if (!objectManager.TryGetObjectWithLogging<Settlement>(obj.What.CurrentSettlementId, out var currentSettlement)) return;
        if (!objectManager.TryGetObjectWithLogging<TroopRoster>(obj.What.LeftMemberRosterId, out var leftMemberRoster)) return;
        if (!objectManager.TryGetObjectWithLogging<TroopRoster>(obj.What.LeftPrisonerRosterId, out var leftPrisonerRoster)) return;

        GameThread.RunSafe(() =>
        {
            for (int i = 0; i < leftMemberRoster.Count; i++)
            {
                TroopRosterElement elementCopyAtIndex = leftMemberRoster.GetElementCopyAtIndex(i);
                if (elementCopyAtIndex.Character.IsHero)
                {
                    EnterSettlementAction.ApplyForCharacterOnly(elementCopyAtIndex.Character.HeroObject, currentSettlement);
                }
            }
            for (int j = 0; j < leftPrisonerRoster.Count; j++)
            {
                TroopRosterElement elementCopyAtIndex2 = leftPrisonerRoster.GetElementCopyAtIndex(j);
                if (elementCopyAtIndex2.Character.IsHero)
                {
                    EnterSettlementAction.ApplyForPrisoner(elementCopyAtIndex2.Character.HeroObject, currentSettlement);
                }
            }
        });
    }

    private void Handle_PrisonersReleasedAndTaken(MessagePayload<PrisonersReleasedAndTaken> obj)
    {
        FlattenedTroop[] takenPrisonerRoster = FlattenedTroopSerializer.Serialize(obj.What.TakenPrisonerRoster, objectManager);
        FlattenedTroop[] releasedPrisonerRoster = FlattenedTroopSerializer.Serialize(obj.What.ReleasedPrisonerRoster, objectManager);

        var message = new ReleaseAndTakePrisoners(takenPrisonerRoster, releasedPrisonerRoster);
        network.SendAll(message);
    }

    private void Handle_ReleaseAndTakePrisoners(MessagePayload<ReleaseAndTakePrisoners> obj)
    {
        FlattenedTroopRoster takenPrisonerRoster = FlattenedTroopSerializer.Deserialize(obj.What.TakenPrisonerRoster, objectManager);
        FlattenedTroopRoster releasedPrisonerRoster = FlattenedTroopSerializer.Deserialize(obj.What.ReleasedPrisonerRoster, objectManager);

        GameThread.RunSafe(() =>
        {
            releasedPrisonerRoster = FilterPlayerPrisonerReleases(releasedPrisonerRoster);
            if (!releasedPrisonerRoster.IsEmpty<FlattenedTroopRosterElement>())
            {
                EndCaptivityAction.ApplyByReleasedByChoice(releasedPrisonerRoster);
            }
            if (!takenPrisonerRoster.IsEmpty<FlattenedTroopRosterElement>())
            {
                TakePrisonerAction.ApplyByTakenFromPartyScreen(takenPrisonerRoster);
            }
        });
    }

    private FlattenedTroopRoster FilterPlayerPrisonerReleases(FlattenedTroopRoster releasedPrisonerRoster)
    {
        var nonPlayerRoster = new FlattenedTroopRoster(4);

        foreach (var element in releasedPrisonerRoster)
        {
            var hero = element.Troop?.HeroObject;
            if (hero != null && hero.IsPlayerHero())
            {
                continue;
            }

            nonPlayerRoster[element.Descriptor] = element;
        }

        return nonPlayerRoster;
    }
}
