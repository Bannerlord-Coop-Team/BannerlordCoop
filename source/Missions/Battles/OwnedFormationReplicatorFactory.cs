using Coop.Api.Messaging;

namespace Missions.Battles;

public interface IOwnedFormationReplicatorFactory
{
    IOwnedFormationReplicator Create(
        ICoopMissionComponent coopMissionComponent,
        IBattleSession session,
        IBattleDeploymentCoordinator deployment);
}

public class OwnedFormationReplicatorFactory : IOwnedFormationReplicatorFactory
{
    private readonly IBattleNetwork network;
    private readonly IMessageBroker messageBroker;
    private readonly IBattlePlayerPartyResolver playerParties;

    public OwnedFormationReplicatorFactory(
        IBattleNetwork network,
        IMessageBroker messageBroker,
        IBattlePlayerPartyResolver playerParties)
    {
        this.network = network;
        this.messageBroker = messageBroker;
        this.playerParties = playerParties;
    }

    public IOwnedFormationReplicator Create(
        ICoopMissionComponent coopMissionComponent,
        IBattleSession session,
        IBattleDeploymentCoordinator deployment) =>
        new OwnedFormationReplicator(network, messageBroker, playerParties, coopMissionComponent, session, deployment);
}
