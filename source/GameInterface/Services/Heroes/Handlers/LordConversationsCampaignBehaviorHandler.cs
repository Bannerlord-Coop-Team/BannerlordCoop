using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using GameInterface.Services.Heroes.Messages.LordConversations;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using Serilog;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.Heroes.Handlers;

internal class LordConversationsCampaignBehaviorHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<LordConversationsCampaignBehaviorHandler>();

    private readonly IObjectManager objectManager;
    private readonly INetwork network;
    private readonly IMessageBroker messageBroker;
    private readonly IPlayerManager playerManager;

    private const int PrisonerLiberationRelationReward = 10;
    private const int LetLordGoReward = 4;

    public LordConversationsCampaignBehaviorHandler(
        IObjectManager objectManager,
        INetwork network,
        IMessageBroker messageBroker,
        IPlayerManager playerManager)
    {
        this.objectManager = objectManager;
        this.network = network;
        this.messageBroker = messageBroker;
        this.playerManager = playerManager;

        messageBroker.Subscribe<LiberateLordPrisoner>(Handle_LiberateLordPrisoner);
        messageBroker.Subscribe<NetworkLiberateLordPrisoner>(Handle_NetworkLiberateLordPrisoner);

        messageBroker.Subscribe<TakeLordPrisoner>(Handle_TakeLordPrisoner);
        messageBroker.Subscribe<NetworkTakeLordPrisoner>(Handle_NetworkTakeLordPrisoner);

        messageBroker.Subscribe<LordHelpedInBattle>(Handle_LordHelpedInBattle);
        messageBroker.Subscribe<NetworkLordHelpedInBattle>(Handle_NetworkLordHelpedInBattle);

        messageBroker.Subscribe<LordDefeatToRelease>(Handle_LordDefeatToRelease);
        messageBroker.Subscribe<NetworkLordDefeatToRelease>(Handle_NetworkLordDefeatToRelease);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<LiberateLordPrisoner>(Handle_LiberateLordPrisoner);
        messageBroker.Unsubscribe<NetworkLiberateLordPrisoner>(Handle_NetworkLiberateLordPrisoner);

        messageBroker.Unsubscribe<TakeLordPrisoner>(Handle_TakeLordPrisoner);
        messageBroker.Unsubscribe<NetworkTakeLordPrisoner>(Handle_NetworkTakeLordPrisoner);

        messageBroker.Unsubscribe<LordHelpedInBattle>(Handle_LordHelpedInBattle);
        messageBroker.Unsubscribe<NetworkLordHelpedInBattle>(Handle_NetworkLordHelpedInBattle);

        messageBroker.Unsubscribe<LordDefeatToRelease>(Handle_LordDefeatToRelease);
        messageBroker.Unsubscribe<NetworkLordDefeatToRelease>(Handle_NetworkLordDefeatToRelease);
    }

    private void Handle_LiberateLordPrisoner(MessagePayload<LiberateLordPrisoner> obj)
    {
        if (!objectManager.TryGetIdWithLogging(obj.What.MainHero, out var mainHeroId)) return;
        if (!objectManager.TryGetIdWithLogging(obj.What.ConversationHero, out var conversationHeroId)) return;

        network.SendAll(new NetworkLiberateLordPrisoner(mainHeroId, conversationHeroId));
    }

    private void Handle_NetworkLiberateLordPrisoner(MessagePayload<NetworkLiberateLordPrisoner> obj)
    {
        var data = obj.What;

        GameThread.RunSafe(() =>
        {
            if (!playerManager.IsSenderControllingHero(obj.Who, data.MainHeroId)) return;
            if (!objectManager.TryGetObjectWithLogging<Hero>(data.MainHeroId, out var playerHero)) return;
            if (!objectManager.TryGetObjectWithLogging<Hero>(data.ConversationHeroId, out var conversationHero)) return;
            if (!conversationHero.IsPrisoner) return;

            ChangeRelationAction.ApplyRelationChangeBetweenHeroes(playerHero, conversationHero, PrisonerLiberationRelationReward);
            EndCaptivityAction.ApplyByReleasedAfterBattle(conversationHero);
        },
        context: nameof(Handle_NetworkLiberateLordPrisoner));
    }

    private void Handle_TakeLordPrisoner(MessagePayload<TakeLordPrisoner> obj)
    {
        if (!objectManager.TryGetIdWithLogging(obj.What.MainParty, out var mainPartyId)) return;
        if (!objectManager.TryGetIdWithLogging(obj.What.ConversationHero, out var conversationHeroId)) return;

        network.SendAll(new NetworkTakeLordPrisoner(mainPartyId, conversationHeroId));
    }

    private void Handle_NetworkTakeLordPrisoner(MessagePayload<NetworkTakeLordPrisoner> obj)
    {
        var data = obj.What;

        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObjectWithLogging<PartyBase>(data.MainPartyId, out var mainParty)) return;
            if (!objectManager.TryGetObjectWithLogging<Hero>(data.ConversationHeroId, out var conversationHero)) return;
            // The lord may have died or been taken prisoner while the player was deciding.
            if (!conversationHero.IsAlive || conversationHero.PartyBelongedToAsPrisoner != null) return;

            // A defeated lord can still lead his party. A stale answer must not pull him out of another party.
            var heroParty = conversationHero.PartyBelongedTo;
            if (heroParty != null && heroParty != mainParty.MobileParty && heroParty.LeaderHero != conversationHero)
            {
                Logger.Warning("Ignored taking {HeroId} prisoner because it is in {PartyId}",
                    data.ConversationHeroId, heroParty.StringId);
                return;
            }

            TakePrisonerAction.Apply(mainParty, conversationHero);
        },
        context: nameof(Handle_NetworkTakeLordPrisoner));
    }

    private void Handle_LordHelpedInBattle(MessagePayload<LordHelpedInBattle> obj)
    {
        if (!objectManager.TryGetIdWithLogging(obj.What.MainHero, out var mainHeroId)) return;
        if (!objectManager.TryGetIdWithLogging(obj.What.ConversationHero, out var conversationHeroId)) return;

        network.SendAll(new NetworkLordHelpedInBattle(mainHeroId, conversationHeroId));
    }

    private void Handle_NetworkLordHelpedInBattle(MessagePayload<NetworkLordHelpedInBattle> obj)
    {
        var data = obj.What;

        GameThread.RunSafe(() =>
        {
            if (!objectManager.TryGetObjectWithLogging<Hero>(data.MainHeroId, out var mainHero)) return;
            if (!objectManager.TryGetObjectWithLogging<Hero>(data.ConversationHeroId, out var conversationHero)) return;

            // TODO: PlayerMapEvent will be null. Need to get relation change without it
            //ChangeRelationAction.ApplyRelationChangeBetweenHeroes(mainHero, conversationHero, relationChange);

            if (conversationHero.IsPrisoner)
            {
               EndCaptivityAction.ApplyByReleasedAfterBattle(conversationHero);
            }
        },
        context: nameof(Handle_NetworkLordHelpedInBattle));
    }

    private void Handle_LordDefeatToRelease(MessagePayload<LordDefeatToRelease> obj)
    {
        if (!objectManager.TryGetIdWithLogging(obj.What.MainHero, out var mainHeroId)) return;
        if (!objectManager.TryGetIdWithLogging(obj.What.ConversationHero, out var conversationHeroId)) return;

        network.SendAll(new NetworkLordDefeatToRelease(mainHeroId, conversationHeroId));
    }

    private void Handle_NetworkLordDefeatToRelease(MessagePayload<NetworkLordDefeatToRelease> obj)
    {
        var data = obj.What;

        GameThread.RunSafe(() =>
        {
            if (!playerManager.IsSenderControllingHero(obj.Who, data.MainHeroId)) return;
            if (!objectManager.TryGetObjectWithLogging<Hero>(data.MainHeroId, out var mainHero)) return;
            if (!objectManager.TryGetObjectWithLogging<Hero>(data.ConversationHeroId, out var conversationHero)) return;

            if (conversationHero.IsPrisoner)
            {
                EndCaptivityAction.ApplyByReleasedAfterBattle(conversationHero);
            }
            else
            {
                MakeHeroFugitiveAction.Apply(conversationHero, false);
            }

            ChangeRelationAction.ApplyRelationChangeBetweenHeroes(mainHero, conversationHero, LetLordGoReward);
        },
        context: nameof(Handle_NetworkLordDefeatToRelease));
    }
}
