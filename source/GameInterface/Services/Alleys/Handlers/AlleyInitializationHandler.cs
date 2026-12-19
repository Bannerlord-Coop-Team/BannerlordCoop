using Common;
using Coop.Api.Messaging;
using GameInterface.Services.Alleys.Interfaces;
using GameInterface.Services.Alleys.Messages;
using GameInterface.Services.Heroes.Messages;
using GameInterface.Services.ObjectManager;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;

namespace GameInterface.Services.Alleys.Handlers;

/// <summary>
/// On a joining client, restores the player's alley management data (garrison + overseer) from the
/// transferred CoopSession once that client's main hero is known, so its manage-alley menus work
/// after joining. Mirrors WorkshopsCampaignBehaviorInitializationHandler.
/// </summary>
internal class AlleyInitializationHandler : IHandler
{
    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly IAlleyCampaignBehaviorInterface behaviorInterface;
    private readonly IAlleyGarrisonData garrisonData;

    private AlleyPlayerData alleyPlayerData;

    public AlleyInitializationHandler(
        IMessageBroker messageBroker,
        IObjectManager objectManager,
        IAlleyCampaignBehaviorInterface behaviorInterface,
        IAlleyGarrisonData garrisonData)
    {
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
        this.behaviorInterface = behaviorInterface;
        this.garrisonData = garrisonData;

        messageBroker.Subscribe<InitializeClientAlleyData>(Handle);
        messageBroker.Subscribe<PlayerHeroChanged>(Handle);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<InitializeClientAlleyData>(Handle);
        messageBroker.Unsubscribe<PlayerHeroChanged>(Handle);
    }

    private void Handle(MessagePayload<InitializeClientAlleyData> payload)
    {
        alleyPlayerData = payload.What.AlleyPlayerData;
        GameThread.RunSafe(() => behaviorInterface.ClientAlleyData = payload.What.AlleyPlayerData?.ManagementDataPerAlley
            ?? new Dictionary<string, AlleyManagementData>());
    }

    private void Handle(MessagePayload<PlayerHeroChanged> payload)
    {
        if (ModInformation.IsServer) return;

        var newHero = payload.What.NewHero;
        if (newHero == null) return;

        var managementData = alleyPlayerData?.ManagementDataPerAlley;
        if (managementData == null) return;

        GameThread.RunSafe(() =>
        {
            foreach (var pair in managementData)
            {
                if (!objectManager.TryGetObjectWithLogging<Alley>(pair.Key, out var alley)) continue;
                if (alley.Owner != newHero) continue;

                Hero overseer = null;
                if (pair.Value.OverseerId != null) objectManager.TryGetObjectWithLogging(pair.Value.OverseerId, out overseer);

                behaviorInterface.AddOrUpdatePlayerAlleyData(
                    alley,
                    overseer,
                    garrisonData.FromData(pair.Value.Garrison),
                    new CampaignTime(pair.Value.LastRecruitTimeTicks));

                // Restore an in-progress attack so the confront-alley menu works after joining mid-attack;
                // no map notice, it would be stale.
                if (pair.Value.UnderAttackByAlleyId != null &&
                    objectManager.TryGetObjectWithLogging<Alley>(pair.Value.UnderAttackByAlleyId, out var attacker))
                {
                    behaviorInterface.SetPlayerAlleyUnderAttackByAi(alley, attacker, pair.Value.AttackResponseDueDate, showNotification: false);
                }
            }
        });
    }
}
