using Coop.Api.Messaging;
using GameInterface.Services.Armies.Messages;
using GameInterface.Services.Armies.Patches;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.Armies;

public interface IArmyLeaver
{
    /// <summary>
    /// Takes a party out of its army and replicates the removal to clients. Server side.
    /// </summary>
    void Remove(MobileParty party, Army army);
}

/// <summary>
/// Removes a party from its army on the server and replicates the removal to clients.
/// </summary>
internal sealed class ArmyLeaver : IArmyLeaver
{
    private readonly IMessageBroker messageBroker;

    public ArmyLeaver(IMessageBroker messageBroker)
    {
        this.messageBroker = messageBroker;
    }

    public void Remove(MobileParty party, Army army)
    {
        // RemoveMobilePartyInArmy edits army._parties directly, so OnRemovePartyInternalPrefix never publishes this
        messageBroker.Publish(party, new MobilePartyInArmyRemoved(army, party, clientMobileParty: null));
        ArmyPatches.RemoveMobilePartyInArmy(party, army, clientMobileParty: null);
    }
}
