using Common.Messaging;
using GameInterface.Services.Armies.Messages;
using GameInterface.Services.Armies.Patches;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.Armies;

public interface IArmyLeaver
{
    /// <summary>
    /// Takes this client's own party out of its army, if it is in one. Client side.
    /// </summary>
    void Leave(MobileParty party);

    /// <summary>
    /// Takes this client's own party out of its army, if it is in one and charges influence. Client side.
    /// </summary>
    void Abandon(MobileParty party);

    /// <summary>
    /// Takes a party out of its army and replicates the removal to clients. Server side.
    /// </summary>
    void Remove(MobileParty party, Army army);
}

/// <summary>
/// Takes a party out of its army, as a client's own leave or as a server-side removal replicated to clients.
/// </summary>
internal sealed class ArmyLeaver : IArmyLeaver
{
    private readonly IMessageBroker messageBroker;

    public ArmyLeaver(IMessageBroker messageBroker)
    {
        this.messageBroker = messageBroker;
    }

    public void Leave(MobileParty party)
    {
        var army = party.Army;
        if (army == null) return;

        messageBroker.Publish(army, new MobilePartyInArmyRemoved(army, party, clientMobileParty: party));
    }

    public void Abandon(MobileParty party)
    {
        var army = party.Army;
        if (army == null) return;

        messageBroker.Publish(army, new AbandonArmy(army, party));
    }

    public void Remove(MobileParty party, Army army)
    {
        // RemoveMobilePartyInArmy edits army._parties directly, so OnRemovePartyInternalPrefix never publishes this
        messageBroker.Publish(party, new MobilePartyInArmyRemoved(army, party, clientMobileParty: null));
        ArmyPatches.RemoveMobilePartyInArmy(party, army, clientMobileParty: null);
    }
}
