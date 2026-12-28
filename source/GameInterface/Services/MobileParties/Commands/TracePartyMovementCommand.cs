using Common.Logging;
using Coop.Api.Commands;
using Coop.Api.Messaging;
using GameInterface.Services.GameState.Messages;
using GameInterface.Services.MobileParties.Messages.Behavior;
using GameInterface.Services.PlayerCaptivityService.Messages;
using GameInterface.Utils.Commands;
using Serilog;
using System;
using System.Diagnostics;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MobileParties.Commands;

/// <summary>Traces one party locally so movement on both peers can be compared at the same campaign time.</summary>
internal sealed class TracePartyMovementCommand : ICoopCommand, IDisposable
{
    private static readonly ILogger Logger = LogManager.GetLogger<TracePartyMovementCommand>();
    private readonly ICommandObjectResolver resolver;
    private readonly IMessageBroker messageBroker;
    private readonly Stopwatch interval = new Stopwatch();
    private MobileParty party;
    private string partyId;
    private CampaignVec2 lastPosition;
    private (MoveModeType Mode, MobileParty Target, CampaignVec2 Point, bool Paused, bool Moved, float Speed) lastState;
    private double simulationDt;
    private double movingDt;
    private double distance;

    public TracePartyMovementCommand(ICommandObjectResolver resolver, IMessageBroker messageBroker)
    {
        this.resolver = resolver;
        this.messageBroker = messageBroker;
    }

    public string Prefix => "coop.debug.mobileparty";
    public string Name => "trace_movement";
    public string Description => "Logs one party's movement to the local co-op log every 250 ms and on movement changes.";
    public CoopCommandSide Side => CoopCommandSide.Both;
    public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
    {
        new ExpectedArgs("party_id", "Party name or id, or off to stop tracing."),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (string.Equals(args[0], "off", StringComparison.OrdinalIgnoreCase))
        {
            Stop();
            return new CoopCommandResult(true, "Stopped tracing party movement.");
        }

        if (!resolver.TryResolveMobileParty(args[0], out var selected, out var error))
            return new CoopCommandResult(false, error, "command_failed");

        Stop();
        party = selected;
        partyId = resolver.DisplayId(party);
        lastPosition = party.Position;
        simulationDt = movingDt = distance = 0d;
        messageBroker.Subscribe<CampaignTick>(OnTick);
        messageBroker.Subscribe<UpdatePartyBehavior>(OnOrder);
        messageBroker.Subscribe<GameLoadStarted>(OnReset);
        messageBroker.Subscribe<GameExited>(OnReset);
        return new CoopCommandResult(true, $"Tracing movement of {partyId}.");
    }

    public void Dispose() => Stop();

    private void OnReset<T>(MessagePayload<T> payload) where T : IMessage => Stop();

    private void Stop()
    {
        if (party == null) return;
        messageBroker.Unsubscribe<CampaignTick>(OnTick);
        messageBroker.Unsubscribe<UpdatePartyBehavior>(OnOrder);
        messageBroker.Unsubscribe<GameLoadStarted>(OnReset);
        messageBroker.Unsubscribe<GameExited>(OnReset);
        party = null;
        partyId = null;
        lastState = default;
        interval.Reset();
    }

    private void OnOrder(MessagePayload<UpdatePartyBehavior> payload)
    {
        var data = payload.What.BehaviorUpdateData;
        if (!payload.What.AlreadyOnGameThread || data.MobilePartyId != partyId) return;

        // The behavior handler may already have applied a forced correction. Keep the last tick's position.
        Logger.Information(
            "[PartyMovement] Received Utc={Utc:O} Party={PartyId} Ticks={Ticks} Mode={Mode} ForcePosition={Forced} " +
            "LastTick=({LastX:R},{LastY:R}) Sender=({SenderX:R},{SenderY:R}) MovePoint=({MoveX:R},{MoveY:R})",
            DateTime.UtcNow, partyId, CampaignTime.Now.NumTicks, data.PartyMoveMode, data.ForcePosition,
            lastPosition.X, lastPosition.Y, data.PartyPosition.X, data.PartyPosition.Y,
            data.MoveTargetPoint.X, data.MoveTargetPoint.Y);
    }

    private void OnTick(MessagePayload<CampaignTick> payload)
    {
        if (!party.IsActive)
        {
            Stop();
            return;
        }

        // Campaign.Tick can clear CampaignDt after movement. Read the delta the movement workers actually received.
        var campaign = Campaign.Current;
        float dt = campaign._tickData._currentDt;
        var position = party.Position;
        float step = lastPosition.Distance(position);
        lastPosition = position;
        simulationDt += dt;
        if (step > 0f) movingDt += dt;
        distance += step;

        // A moving chase target changes coordinates every frame. Only its identity changes the order.
        var point = party.PartyMoveMode == MoveModeType.Point ? party.MoveTargetPoint : default;
        var state = (party.PartyMoveMode, party.MoveTargetParty, point, dt == 0f, step > 0f, party._lastCalculatedSpeed);
        if (interval.IsRunning && interval.ElapsedMilliseconds < 250 && state == lastState) return;

        lastState = state;
        interval.Restart();
        var target = party.MoveTargetParty?.Position ?? party.MoveTargetPoint;
        Logger.Information(
            "[PartyMovement] Utc={Utc:O} Party={PartyId} Ticks={Ticks} TimeMode={TimeMode} FrameDt={FrameDt:R} " +
            "TotalDt={TotalDt:R} MovingDt={MovingDt:R} Distance={Distance:R} Step={Step:R} Position=({X:R},{Y:R}) " +
            "Behavior={Behavior} Mode={Mode} TargetParty={TargetParty} Target=({TargetX:R},{TargetY:R}) " +
            "MovePoint=({MoveX:R},{MoveY:R}) Next=({NextX:R},{NextY:R}) Face={Face} Night={Night} " +
            "CachedWeather={Weather} BaseSpeed={BaseSpeed:R} CachedSpeed={CachedSpeed:R} " +
            "Version={Version} SpeedVersion={SpeedVersion}",
            DateTime.UtcNow, partyId, CampaignTime.Now.NumTicks, campaign.TimeControlMode, dt,
            simulationDt, movingDt, distance, step, position.X, position.Y,
            party.DefaultBehavior, party.PartyMoveMode, resolver.DisplayId(party.MoveTargetParty), target.X, target.Y,
            party.MoveTargetPoint.X, party.MoveTargetPoint.Y,
            party.NextTargetPosition.X, party.NextTargetPosition.Y, party.CurrentNavigationFace.FaceIndex,
            campaign.IsNight, party._lastWeatherTerrainEffect, party.LastCalculatedBaseSpeed, party._lastCalculatedSpeed,
            party.VersionNo, party._partyPureSpeedLastCheckVersion);
    }
}
