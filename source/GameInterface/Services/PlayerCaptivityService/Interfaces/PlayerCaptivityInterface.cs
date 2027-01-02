using Common.Util;
using Coop.Api.Messaging;
using GameInterface.Services.PlayerCaptivityService.Messages;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.PlayerCaptivityService.Interfaces;

/// <summary>Repairs a client's copy of a hero's captivity from the server's result.</summary>
internal interface IPlayerCaptivityInterface : IGameAbstraction
{
    void SetCaptor(Hero hero, PartyBase captor);
}

/// <inheritdoc cref="IPlayerCaptivityInterface"/>
internal class PlayerCaptivityInterface : IPlayerCaptivityInterface
{
    private readonly IMessageBroker messageBroker;

    public PlayerCaptivityInterface(IMessageBroker messageBroker)
    {
        this.messageBroker = messageBroker;
    }

    public void SetCaptor(Hero hero, PartyBase captor)
    {
        using (new AllowedThread())
        {
            var previous = hero.PartyBelongedToAsPrisoner;
            if (captor == null && hero.IsPrisoner)
                hero.ChangeState(Hero.CharacterStates.Active);
            else if (captor != null && !hero.IsPrisoner)
                hero.ChangeState(Hero.CharacterStates.Prisoner);

            if (previous != captor)
            {
                var roster = previous?.PrisonRoster;
                var count = roster?.GetTroopCount(hero.CharacterObject) ?? 0;
                if (count > 0) roster.RemoveTroop(hero.CharacterObject, count);
                hero.PartyBelongedToAsPrisoner = captor;
            }
            else if (hero == Hero.MainHero && Campaign.Current.PlayerCaptivity?._captorParty != captor)
            {
                // The setter only refreshes the local menus when the reference changes.
                messageBroker.Publish(this, new PlayerCaptivityChanged(captor));
            }
        }
    }
}
