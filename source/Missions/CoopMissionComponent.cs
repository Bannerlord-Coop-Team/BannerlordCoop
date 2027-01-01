using Common.BattleBenchmark;
using Missions.Agents;
using Missions.Agents.Handlers;
using Missions.Battles;
using Missions.Missiles.Handlers;

namespace Missions;

public interface ICoopMissionComponent
{
    INetworkAgentRegistry AgentRegistry { get; }
    INetworkWorldItemRegistry WorldItemRegistry { get; }
    /// <summary>Network identities of naval hulls in this mission.</summary>
    INetworkShipRegistry ShipRegistry { get; }
    IMissileHandler MissileHandler { get; }
    IAgentMovementHandler AgentMovementHandler { get; }
    IAgentActionHandler AgentActionHandler { get; }
    IAgentVoiceHandler AgentVoiceHandler { get; }
    IWeaponDropHandler WeaponDropHandler { get; }
    IWeaponPickupHandler WeaponPickupHandler { get; }
    IShieldDamageHandler ShieldDamageHandler { get; }
    ICombatHitPresentationHandler CombatHitPresentationHandler { get; }
    IAgentDeathHandler AgentDeathHandler { get; }
    IBattleBenchmarkRecorder BattleBenchmark { get; }
}

public class CoopMissionComponent : ICoopMissionComponent
{
    public INetworkAgentRegistry AgentRegistry { get; }

    public INetworkWorldItemRegistry WorldItemRegistry { get; }

    public INetworkShipRegistry ShipRegistry { get; }

    public IMissileHandler MissileHandler { get; }
    public IAgentMovementHandler AgentMovementHandler { get; }
    public IAgentActionHandler AgentActionHandler { get; }
    public IAgentVoiceHandler AgentVoiceHandler { get; }

    public IWeaponDropHandler WeaponDropHandler { get; }

    public IWeaponPickupHandler WeaponPickupHandler { get; }

    public IShieldDamageHandler ShieldDamageHandler { get; }

    public ICombatHitPresentationHandler CombatHitPresentationHandler { get; }

    public IAgentDeathHandler AgentDeathHandler { get; }

    public IBattleBenchmarkRecorder BattleBenchmark { get; }


    public CoopMissionComponent(
        INetworkAgentRegistry agentRegistry,
        INetworkWorldItemRegistry worldItemRegistry,
        INetworkShipRegistry shipRegistry,
        IMissileHandler missileHandler,
        IAgentMovementHandler agentMovementHandler,
        IAgentActionHandler agentActionHandler,
        IAgentVoiceHandler agentVoiceHandler,
        IWeaponDropHandler weaponDropHandler,
        IWeaponPickupHandler weaponPickupHandler,
        IShieldDamageHandler shieldDamageHandler,
        ICombatHitPresentationHandler combatHitPresentationHandler,
        IAgentDeathHandler agentDeathHandler,
        IBattleBenchmarkRecorder battleBenchmark
        )
    {
        AgentRegistry = agentRegistry;
        WorldItemRegistry = worldItemRegistry;
        ShipRegistry = shipRegistry;
        MissileHandler = missileHandler;
        AgentMovementHandler = agentMovementHandler;
        AgentActionHandler = agentActionHandler;
        AgentVoiceHandler = agentVoiceHandler;
        WeaponDropHandler = weaponDropHandler;
        WeaponPickupHandler = weaponPickupHandler;
        ShieldDamageHandler = shieldDamageHandler;
        CombatHitPresentationHandler = combatHitPresentationHandler;
        AgentDeathHandler = agentDeathHandler;
        BattleBenchmark = battleBenchmark;
    }
}
