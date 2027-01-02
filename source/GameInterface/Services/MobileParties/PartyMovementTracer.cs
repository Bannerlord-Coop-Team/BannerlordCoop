using Common.Logging;
using Coop.Api.Messaging;
using GameInterface.Services.GameState.Messages;
using GameInterface.Services.MobileParties.Messages.Behavior;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.PlayerCaptivityService.Messages;
using GameInterface.Utils.Commands;
using Serilog;
using System;
using System.Diagnostics;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MobileParties;

/// <summary>Logs one party's movement locally, so both peers can be compared at the same campaign time.</summary>
public interface IPartyMovementTracer : IDisposable
{
    /// <summary>Traces the party, replacing any running trace.</summary>
    void Start(MobileParty tracedParty);

    void Stop(string reason);
}

/// <inheritdoc cref="IPartyMovementTracer"/>
internal sealed class PartyMovementTracer : IPartyMovementTracer
{
    internal const int SampleIntervalMs = 250;

    private static readonly ILogger Logger = LogManager.GetLogger<PartyMovementTracer>();
    private readonly ICommandObjectResolver resolver;
    private readonly IMessageBroker messageBroker;
    private readonly IObjectManager objectManager;
    private readonly Stopwatch interval = new Stopwatch();
    private MobileParty party;
    private string partyId;
    private CampaignVec2 lastPosition;
    private (MoveModeType Mode, MobileParty Target, CampaignVec2 Point, bool Paused, bool Moved, float Speed) lastState;
    private double simulationDt;
    private double movingDt;
    private double distance;

    public PartyMovementTracer(ICommandObjectResolver resolver, IMessageBroker messageBroker, IObjectManager objectManager)
    {
        this.resolver = resolver;
        this.messageBroker = messageBroker;
        this.objectManager = objectManager;
    }

    public void Start(MobileParty tracedParty)
    {
        Stop("replaced");
        party = tracedParty;
        partyId = resolver.DisplayId(party);
        lastPosition = party.Position;
        lastState = default;
        interval.Reset();
        simulationDt = movingDt = distance = 0d;
        messageBroker.Subscribe<CampaignTick>(OnTick);
        messageBroker.Subscribe<UpdatePartyBehavior>(OnOrder);
        messageBroker.Subscribe<GameLoadStarted>(OnReset);
        messageBroker.Subscribe<GameExited>(OnReset);
    }

    public void Stop(string reason)
    {
        if (party == null) return;

        Logger.Information(
            "[PartyMovement] Stopped Utc={Utc:O} Party={PartyId} Reason={Reason}", DateTime.UtcNow, partyId, reason);
        messageBroker.Unsubscribe<CampaignTick>(OnTick);
        messageBroker.Unsubscribe<UpdatePartyBehavior>(OnOrder);
        messageBroker.Unsubscribe<GameLoadStarted>(OnReset);
        messageBroker.Unsubscribe<GameExited>(OnReset);
        party = null;
    }

    public void Dispose() => Stop("session ended");

    private void OnReset<T>(MessagePayload<T> payload) where T : IMessage => Stop(typeof(T).Name);

    private void OnOrder(MessagePayload<UpdatePartyBehavior> payload)
    {
        var data = payload.What.BehaviorUpdateData;
        // Only the network receive paths set AlreadyOnGameThread, local publishers leave it false.
        if (!payload.What.AlreadyOnGameThread) return;
        if (!objectManager.TryGetObject(data.MobilePartyId, out MobileParty ordered) || ordered != party) return;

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
            Stop("party inactive");
            return;
        }

        // Campaign.Tick can clear CampaignDt after movement. Read the delta the movement workers actually received.
        float dt = Campaign.Current._tickData._currentDt;
        float step = lastPosition.Distance(party.Position);
        lastPosition = party.Position;
        simulationDt += dt;
        if (step > 0f) movingDt += dt;
        distance += step;

        // A moving chase target changes coordinates every frame. Only its identity changes the order.
        var point = party.PartyMoveMode == MoveModeType.Point ? party.MoveTargetPoint : default;
        var state = (
            Mode: party.PartyMoveMode,
            Target: party.MoveTargetParty,
            Point: point,
            Paused: dt == 0f,
            Moved: step > 0f,
            Speed: party._lastCalculatedSpeed);
        bool intervalElapsed = !interval.IsRunning || interval.ElapsedMilliseconds >= SampleIntervalMs;
        if (!intervalElapsed && state == lastState) return;

        lastState = state;
        interval.Restart();
        LogSample(dt, step);
    }

    private void LogSample(float dt, float step)
    {
        var campaign = Campaign.Current;
        var target = party.MoveTargetParty?.Position ?? party.MoveTargetPoint;
        var weather = campaign.Models.MapWeatherModel.GetWeatherEventInPosition(party.Position.ToVec2());
        Logger.Information(
            "[PartyMovement] Utc={Utc:O} Party={PartyId} Ticks={Ticks} TimeMode={TimeMode} FrameDt={FrameDt:R} " +
            "TotalDt={TotalDt:R} MovingDt={MovingDt:R} Distance={Distance:R} Step={Step:R} Position=({X:R},{Y:R}) " +
            "Behavior={Behavior} Mode={Mode} TargetParty={TargetParty} Target=({TargetX:R},{TargetY:R}) " +
            "MovePoint=({MoveX:R},{MoveY:R}) Next=({NextX:R},{NextY:R}) Face={Face} Night={Night} " +
            "Weather={Weather} BaseSpeed={BaseSpeed:R} CachedSpeed={CachedSpeed:R} " +
            "Version={Version} DerivedVersion={DerivedVersion} CacheVersion={CacheVersion}",
            DateTime.UtcNow, partyId, CampaignTime.Now.NumTicks, campaign.TimeControlMode, dt,
            simulationDt, movingDt, distance, step, party.Position.X, party.Position.Y,
            party.DefaultBehavior, party.PartyMoveMode, resolver.DisplayId(party.MoveTargetParty), target.X, target.Y,
            party.MoveTargetPoint.X, party.MoveTargetPoint.Y, party.NextTargetPosition.X, party.NextTargetPosition.Y,
            party.CurrentNavigationFace.FaceIndex, campaign.IsNight,
            weather, party.LastCalculatedBaseSpeed, party._lastCalculatedSpeed,
            party.VersionNo, party.GetVersionNoForBaseSpeedCalculation(), party._partyPureSpeedLastCheckVersion);
    }
}
