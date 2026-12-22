#if DEBUG
using Coop.Api.Messaging;
using ProtoBuf;
using System;

namespace GameInterface.Services.MapEvents.NavalScenarios;

/// <summary>DEBUG: a resolved naval scenario, with every preset value and knob the clients act on.</summary>
[ProtoContract(SkipConstructor = true)]
public sealed class NavalScenarioConfig
{
    [ProtoMember(1)]
    public string ScenarioId { get; set; }

    [ProtoMember(2)]
    public string Preset { get; set; }

    /// <summary>The players in staging order; the first one is attacked and enters the battle for everyone.</summary>
    [ProtoMember(3)]
    public string[] ControllerIds { get; set; } = Array.Empty<string>();

    [ProtoMember(4)]
    public int ShipsPerPlayer { get; set; }

    [ProtoMember(5)]
    public int TroopTemplatesPerPlayer { get; set; }

    [ProtoMember(6)]
    public int EnemyHulls { get; set; }

    [ProtoMember(7)]
    public string HullId { get; set; }

    [ProtoMember(8)]
    public NavalScenarioPlacement Placement { get; set; }

    [ProtoMember(9)]
    public float Spacing { get; set; }

    [ProtoMember(10)]
    public float DelaySeconds { get; set; }

    [ProtoMember(11)]
    public float ReconnectSeconds { get; set; }

    [ProtoMember(12)]
    public bool SinkingEnemyHull { get; set; }

    [ProtoMember(13)]
    public bool DisconnectBattleHost { get; set; }

    [ProtoMember(14)]
    public bool LateJoin { get; set; }

    // 20 and 21 are retired: they were the encounter and blockade flags Entry replaced.
    [ProtoMember(15)]
    public NavalScenarioEntry Entry { get; set; }

    [ProtoMember(16)]
    public bool AlliedNpc { get; set; }

    /// <summary>The staged map event; empty until the server started it.</summary>
    [ProtoMember(17)]
    public string MapEventId { get; set; }

    [ProtoMember(18)]
    public bool RetreatSecondPlayer { get; set; }

    /// <summary>With <see cref="DisconnectBattleHost"/>, the first player that is not the battle host disconnects instead.</summary>
    [ProtoMember(19)]
    public bool DisconnectNonHost { get; set; }

    /// <summary>The coastal town or castle the blockade preset uses; empty to let the server pick one.</summary>
    [ProtoMember(22)]
    public string BlockadeSettlementId { get; set; }

    /// <summary>
    /// How many of each player's and the AI fleet's ships carry a fore ballista; 0 leaves the ships as they are. The blockade's
    /// besieger is not armed.
    /// </summary>
    [ProtoMember(23)]
    public int ArmedShipsPerParty { get; set; }

    /// <summary>
    /// With <see cref="DisconnectBattleHost"/>, the player leaves through the main menu (<c>drop=leave</c>) instead of the
    /// server dropping its connection (<c>drop=hard</c>, the default), which takes the real disconnect path.
    /// </summary>
    [ProtoMember(24)]
    public bool GracefulDisconnect { get; set; }

    /// <summary>How many of each player's and the AI fleet's unarmed ships carry a bow ram; 0 leaves the ships as they are.</summary>
    [ProtoMember(25)]
    public int RammedShipsPerParty { get; set; }

    /// <summary>
    /// How many troops each player's party, and the AI fleet a start_naval preset fights, carries below deck as its hulls'
    /// reserve to reinforce, past its ships' deck crew; 0 leaves the troops as the preset tops them up.
    /// </summary>
    [ProtoMember(26)]
    public int ReserveTroops { get; set; }

    /// <summary>Fails the battle host's first AI fleet spawn attempt through its exception path, before any hulls spawn.</summary>
    [ProtoMember(27)]
    public bool FailNpcFleet { get; set; }

    /// <summary>How many ships the allied lord of <see cref="AlliedNpc"/> is topped up to.</summary>
    [ProtoMember(28)]
    public int AlliedShips { get; set; }

    /// <summary>
    /// Every party in the scenario's battle may field 8 ships, vanilla's IgnoreDeploymentLimits base limit before perks: each
    /// client's naval launcher turns that switch on for the battle.
    /// </summary>
    [ProtoMember(29)]
    public bool IgnoreShipLimits { get; set; }

    /// <summary>The first player's clan joins the allied lord's kingdom and leads an army with the allied lord as its member.</summary>
    [ProtoMember(30)]
    public bool PlayerArmy { get; set; }

    public string InitiatorControllerId => ControllerIds.Length == 0 ? null : ControllerIds[0];

    /// <summary>The player who joins the running battle, or null.</summary>
    public string LateJoinerControllerId => LateJoin && ControllerIds.Length > 1 ? ControllerIds[1] : null;

    /// <summary>The player who retreats from the running battle, or null.</summary>
    public string RetreatingControllerId => RetreatSecondPlayer && ControllerIds.Length > 1 ? ControllerIds[1] : null;

    /// <summary>
    /// The player who disconnects and reconnects, given the battle's host: the host itself, or with
    /// <see cref="DisconnectNonHost"/> the first other player; null without a disconnect.
    /// </summary>
    public string DisconnectingControllerId(string hostControllerId)
    {
        if (!DisconnectBattleHost || string.IsNullOrEmpty(hostControllerId)) return null;
        if (!DisconnectNonHost) return hostControllerId;

        foreach (var controllerId in ControllerIds)
        {
            if (controllerId != hostControllerId) return controllerId;
        }

        return null;
    }
}

/// <summary>DEBUG, server to clients: a naval scenario was staged; clients run its automatic steps.</summary>
[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkNavalScenarioStarted : ICommand
{
    [ProtoMember(1)]
    public readonly NavalScenarioConfig Config;

    /// <summary>Re-sent to a player that reconnected while the scenario's battle runs: its disconnect already happened.</summary>
    [ProtoMember(2)]
    public readonly bool Rejoining;

    public NetworkNavalScenarioStarted(NavalScenarioConfig config, bool rejoining = false)
    {
        Config = config;
        Rejoining = rejoining;
    }
}

/// <summary>
/// DEBUG, server to clients: the encounter preset ordered its fleet to engage, so a listed player answers the encounter
/// conversation that comes before the map event, as the player would.
/// </summary>
[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkNavalScenarioEngaging : ICommand
{
    [ProtoMember(1)]
    public readonly NavalScenarioConfig Config;

    public NetworkNavalScenarioEngaging(NavalScenarioConfig config)
    {
        Config = config;
    }
}
#endif
