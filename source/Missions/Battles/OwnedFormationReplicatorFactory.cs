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

    public OwnedFormationReplicatorFactory(
        IBattleNetwork network,
        IMessageBroker messageBroker)
    {
        this.network = network;
        this.messageBroker = messageBroker;
    }

    public IOwnedFormationReplicator Create(
        ICoopMissionComponent coopMissionComponent,
        IBattleSession session,
        IBattleDeploymentCoordinator deployment) =>
        new OwnedFormationReplicator(network, messageBroker, coopMissionComponent, session, deployment);
}
