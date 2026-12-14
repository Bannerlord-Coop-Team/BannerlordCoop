using Common;
using Coop.Api.Messaging;
using Common.Util;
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

        // Applied ahead of the server's echo, because ArmyPatches drops a client's native Army write without publishing it
        messageBroker.Publish(army, new MobilePartyInArmyRemoved(army, party, clientMobileParty: party));
        GameThread.RunSafe(() =>
        {
            using (new AllowedThread())
            {
                ArmyPatches.RemoveMobilePartyInArmyImmediate(party, army, clientMobileParty: party);
            }
        });
    }

    public void Remove(MobileParty party, Army army)
    {
        // RemoveMobilePartyInArmy edits army._parties directly, so OnRemovePartyInternalPrefix never publishes this
        messageBroker.Publish(party, new MobilePartyInArmyRemoved(army, party, clientMobileParty: null));
        ArmyPatches.RemoveMobilePartyInArmy(party, army, clientMobileParty: null);
    }
}
