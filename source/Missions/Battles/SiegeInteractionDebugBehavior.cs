#if DEBUG
using Common;
using HarmonyLib;
using System.Reflection;
using Coop.Api.Messaging;
using GameInterface;
using Missions.Agents.Packets;
using GameInterface.Services.MapEvents.Messages;
using TaleWorlds.Core;
using Missions.Messages;
using Missions.Missiles.Message;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.InputSystem;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.Objects.Usables;
using TaleWorlds.MountAndBlade.View.MissionViews;
using TaleWorlds.MountAndBlade.View.Screens;
using TaleWorlds.ScreenSystem;

namespace Missions.Battles;

public interface ISiegeInteractionDebugBehavior
{
    object Observe(Guid? observedAgentId = null, int? requestedMachineId = null);
}

public sealed class SiegeInteractionDebugBehavior : MissionBehavior, ISiegeInteractionDebugBehavior
{
    private const int UseGameKeyId = 13;
    private readonly IMessageBroker messageBroker;
    private readonly HashSet<string> requests = new HashSet<string>();
    private readonly List<object> inputSamples = new List<object>();
    private readonly Dictionary<int, object> receivedStates = new Dictionary<int, object>();
    private readonly List<object> useDispatchSamples = new List<object>();
    private StandingPoint useDispatchPoint;
    private string useDispatchRequestId;
    private string useDispatchCallerRequestId;
    private int useDispatchMachineId;
    private int useDispatchCalls;
    private int useDispatchPressedCalls;
    private int useDispatchDropped;
    private int useDispatchSequence;
    private int useDispatchThreadId;
    private int stateSequence;
    private int inputGameKeyId = UseGameKeyId;
    private int? observedMachineId;
    private readonly Dictionary<int, int> localShots = new Dictionary<int, int>();
    private readonly Dictionary<int, int> receivedShots = new Dictionary<int, int>();
    private MissionMainAgentInteractionComponent interaction;
    private IFocusable eventFocus;
    private bool? eventInteractable;
    private string requestId;
    private string status = "unexercised";
    private bool pressInvoked;
    private bool externalInputArmed;
    private int inputVirtualKey;
    private bool edgeObserved;
    private bool edgeCleared;
    private int tick;
    private int pressTick;
    private bool removed;
    private Agent capturedAgent;
    private BattleEndLogic capturedBattleEndLogic;
    private Vec3 capturedPosition;
    private Vec3 capturedLookDirection;
    private MissionScreen capturedScreen;
    private Camera capturedCamera;
    private Camera stagingCamera;
    private float capturedCameraBearing;
    private float capturedCameraElevation;
    private bool nativeCameraStaged;
    private object nativeAimTarget;
    private Guid? watchedAgentId;
    private object observerFrame;
    private object functionalAction;
    private EquipmentIndex previousMainHand;
    private ItemObject previousMainHandItem;
    private bool capturedExtraSlotEmpty;
    private ItemObject ownedForkItem;
    private ItemObject ownedAmmoItem;
    private EquipmentIndex preparedArrowSlot = EquipmentIndex.None;
    private ItemObject preparedArrowItem;
    private ItemModifier preparedArrowModifier;
    private short preparedArrowAmount;
    private bool fixtureRestored;
    private string captureFailureReason;
    private Agent dismountAgent;
    private StonePile ownedRockPile;
    private bool rockPickupInvoked;
    private string rockRequestId;
    private string rockSessionId;
    private string rockControllerId;
    private Guid rockAgentId;
    private long rockAuthorityRevision;
    private MissionMainAgentController rockController;
    private Agent.MovementControlFlag rockAppliedAttack;
    private readonly System.Diagnostics.Stopwatch rockClock = new System.Diagnostics.Stopwatch();
    private string rockPhase = "unarmed";
    private int rockFrames;
    private int rockHeldFrames;
    private int rockReleaseEdges;
    private int rockReleaseFrame;
    private bool rockAttackRelease;
    private bool rockAmmoConsumed;
    private bool rockShotObserved;
    private bool rockEvidenceOverflow;
    private readonly List<object> rockTransitions = new List<object>();
    private readonly List<object> rockConsumption = new List<object>();
    private readonly List<object> rockProjectiles = new List<object>();

    public override MissionBehaviorType BehaviorType => MissionBehaviorType.Other;

    public SiegeInteractionDebugBehavior(IMessageBroker messageBroker)
    {
        this.messageBroker = messageBroker;
        messageBroker.Subscribe<NetworkSiegeInteractionDebugRequest>(Handle);
        messageBroker.Subscribe<NetworkSiegeMachineState>(ObserveReceivedState);
        messageBroker.Subscribe<SiegeWeaponFired>(ObserveLocalShot);
        messageBroker.Subscribe<NetworkSiegeWeaponFired>(ObserveReceivedShot);
        messageBroker.Subscribe<AgentShoot>(ObserveRockShot);
        messageBroker.Subscribe<NetworkAgentShoot>(ObserveRockPacket);
        messageBroker.Subscribe<MissileReconstructed>(ObserveRockReconstruction);
    }

    public override void OnPreDisplayMissionTick(float dt)
    {
        tick++;
        if (RockThrowActive && rockClock.ElapsedMilliseconds >= 10000) CancelRockThrow("deadline_rejected");
        UpdateDismount();
        BindObserver();
        if ((!pressInvoked && !externalInputArmed) || edgeCleared || inputSamples.Count >= 300) return;
        var screen = ScreenManager.TopScreen as MissionScreen;
        if (screen?.SceneLayer?.Input == null) return;
        var input = screen.SceneLayer.Input;
        bool pressed = input.IsGameKeyPressed(inputGameKeyId);
        bool down = input.IsGameKeyDown(inputGameKeyId);
        bool released = input.IsGameKeyReleased(inputGameKeyId);
        var registeredKey = inputGameKeyId >= 0 && inputGameKeyId < input._registeredGameKeys.Count
            ? input._registeredGameKeys[inputGameKeyId] : null;
        var keyboardKey = registeredKey?.KeyboardKey;
        RecordInputSample(pressed, down, released, new
        {
            contextType = input.GetType().FullName,
            contextId = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(input),
            layerType = screen.SceneLayer.GetType().FullName,
            layerId = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(screen.SceneLayer),
            isKeysAllowed = input.IsKeysAllowed,
            registeredGameKeyId = registeredKey?.Id,
            registeredCategory = registeredKey?.MainCategoryId,
            registeredKeyboardKey = keyboardKey?.InputKey.ToString(),
            registeredVirtualKey = keyboardKey == null ? (int?)null : Input.GetVirtualKeyCode(keyboardKey.InputKey),
            armedVirtualKey = inputVirtualKey,
            rawPressed = keyboardKey == null ? (bool?)null : Input.IsKeyPressed(keyboardKey.InputKey),
            rawDown = keyboardKey == null ? (bool?)null : Input.IsKeyDown(keyboardKey.InputKey),
            rawReleased = keyboardKey == null ? (bool?)null : Input.IsKeyReleased(keyboardKey.InputKey)
        });
    }

    internal void RecordInputSample(bool pressed, bool down, bool released, object nativeInput = null)
    {
        edgeObserved |= pressed || down;
        edgeCleared = edgeObserved && tick > pressTick && !pressed && !down;
        inputSamples.Add(new { tick, recordedUtc = DateTime.UtcNow.ToString("O"), pressed, down, released, nativeInput });
        if (edgeCleared) status = "input_edge_cleared";
        else if (inputSamples.Count == 300) status = "unexercised_input_lifecycle";
    }

    internal object ReadUseDispatch()
    {
        lock (useDispatchSamples)
            return new { handlerCalls = useDispatchCalls, pressedCalls = useDispatchPressedCalls,
                dropped = useDispatchDropped, samples = useDispatchSamples.ToArray() };
    }

    internal void AppendUseDispatch(object observation)
    {
        lock (useDispatchSamples)
        {
            if (useDispatchSamples.Count < 16) useDispatchSamples.Add(observation);
            else useDispatchDropped++;
        }
    }

    internal int ObserveUseDispatch(object instance, string method, object[] args, int call = 0,
        Exception failure = null, string expectedRequestId = null)
    {
        string observationRequestId = useDispatchRequestId;
        if (removed || Mission == null || useDispatchPoint == null || capturedAgent == null ||
            observationRequestId != requestId ||
            (expectedRequestId != null && expectedRequestId != observationRequestId) ||
            !ReferenceEquals(Mission, TaleWorlds.MountAndBlade.Mission.Current) ||
            !ReferenceEquals(capturedAgent, Mission.MainAgent) ||
            (instance is Agent actor ? !ReferenceEquals(actor, capturedAgent) : !ReferenceEquals(instance, interaction))) return 0;
        bool entry = call == 0;
        int threadId = System.Threading.Thread.CurrentThread.ManagedThreadId;
        try
        {
            object stop = null;
            lock (useDispatchSamples)
            {
                if (observationRequestId != useDispatchRequestId || observationRequestId != requestId) return 0;
                if (entry && method == nameof(Agent.StopUsingGameObjectAux))
                {
                    string[] callers = null;
                    if (threadId != useDispatchThreadId && useDispatchCallerRequestId != observationRequestId)
                    {
                        useDispatchCallerRequestId = observationRequestId;
                        callers = new System.Diagnostics.StackTrace(1, false).GetFrames()?.Take(8).Select(frame =>
                        {
                            var caller = frame.GetMethod();
                            string name = $"{caller?.DeclaringType?.FullName}.{caller?.Name}";
                            return name.Length <= 256 ? name : name.Substring(0, 256);
                        }).ToArray();
                    }
                    stop = new
                    {
                        isSuccessful = args != null && args.Length == 2 && args[0] is bool successful ? (bool?)successful : null,
                        flags = args != null && args.Length == 2 && args[1] is Agent.StopUsingGameObjectFlags flags ? (int?)flags : null,
                        callers
                    };
                }
                if (threadId != useDispatchThreadId)
                {
                    if (entry) call = System.Threading.Interlocked.Increment(ref useDispatchSequence);
                    AppendUseDispatch(new { requestId = observationRequestId, call, method,
                        phase = entry ? "entry" : "exit", tick, recordedUtc = DateTime.UtcNow.ToString("O"),
                        threadId, stop, observationError = "non_game_thread", exception = failure?.GetType().FullName });
                    return call;
                }
            }
            var input = capturedScreen?.SceneLayer?.Input;
            bool pressed = input?.IsGameKeyPressed(UseGameKeyId) == true;
            if (entry && method == nameof(MissionMainAgentInteractionComponent.FocusStateCheckTick))
            {
                useDispatchCalls++;
                if (pressed) useDispatchPressedCalls++;
                if (useDispatchCalls != 1 && !pressed) return 0;
            }
            object vanillaPredicate = null;
            if (entry && method == nameof(MissionMainAgentInteractionComponent.FocusStateCheckTick))
            {
                IFocusable currentInteractable = null;
                UsableMissionObject usable = null;
                bool? mainIsUsingGameObject = null;
                bool? mainIsAbleToUseMachine = null;
                bool? hasUser = null;
                bool? hasAIUser = null;
                bool? objectHasVacantPosition = null;
                string branch = "unclassified";
                if (!pressed)
                {
                    branch = "input_not_pressed";
                }
                else if (!Mission.IsMainAgentItemInteractionEnabled)
                {
                    branch = "item_interaction_gate_requires_mountable_check";
                }
                else if (capturedScreen?.IsRadialMenuActive == true)
                {
                    branch = "radial_menu_active";
                }
                else if (Mission.IsOrderMenuOpen)
                {
                    branch = "order_menu_open";
                }
                else
                {
                    mainIsUsingGameObject = capturedAgent.IsUsingGameObject;
                    bool continueToTarget = true;
                    if (mainIsUsingGameObject == true &&
                        !(capturedAgent.CurrentlyUsedGameObject is SpawnedItemEntity))
                    {
                        currentInteractable = interaction?._currentInteractableObject;
                        var otherAgent = currentInteractable as Agent;
                        var standingPoint = capturedAgent.CurrentlyUsedGameObject as StandingPoint;
                        if (!(otherAgent != null && standingPoint != null &&
                            !standingPoint.PlayerStopsUsingWhenInteractsWithOther))
                        {
                            branch = "main_already_using";
                            continueToTarget = false;
                        }
                    }
                    if (continueToTarget)
                    {
                        currentInteractable = interaction?._currentInteractableObject;
                        usable = currentInteractable as UsableMissionObject;
                        if (usable != null)
                        {
                            if (mainIsUsingGameObject == true)
                            {
                                branch = "usable_main_already_using";
                            }
                            else
                            {
                                mainIsAbleToUseMachine = capturedAgent.IsAbleToUseMachine();
                                if (mainIsAbleToUseMachine != true)
                                {
                                    branch = "usable_unable_to_use";
                                }
                                else if (usable is SpawnedItemEntity)
                                {
                                    branch = "usable_spawned_item";
                                }
                                else
                                {
                                    objectHasVacantPosition = capturedAgent.ObjectHasVacantPosition(usable);
                                    hasUser = usable.HasUser;
                                    hasAIUser = hasUser == true ? usable.HasAIUser : null;
                                    branch = objectHasVacantPosition == true ? "usable_dispatch" : "usable_not_vacant";
                                }
                            }
                        }
                        else
                        {
                            mainIsAbleToUseMachine = capturedAgent.IsAbleToUseMachine();
                            branch = currentInteractable is Agent
                                ? (mainIsAbleToUseMachine == true ? "agent_dispatch" : "agent_unable_to_use")
                                : (mainIsAbleToUseMachine == true ? "return_without_dispatch" : "non_agent_unable_to_use");
                        }
                    }
                }
                vanillaPredicate = new
                {
                    target = Describe(currentInteractable),
                    targetType = currentInteractable?.GetType().FullName,
                    isUsableMissionObject = usable != null,
                    isSpawnedItemEntity = usable is SpawnedItemEntity,
                    mainIsUsingGameObject,
                    mainIsAbleToUseMachine,
                    hasUser,
                    hasAIUser,
                    objectHasVacantPosition,
                    branch
                };
            }
            if (entry) call = System.Threading.Interlocked.Increment(ref useDispatchSequence);
            ContainerProvider.TryResolve<INetworkAgentRegistry>(out var registry);
            CoopAgentInfo info = null;
            CoopAgentInfo userInfo = null;
            registry?.TryGetAgentInfo(capturedAgent, out info);
            var user = useDispatchPoint.UserAgent;
            if (user != null) registry?.TryGetAgentInfo(user, out userInfo);
            var session = Mission.GetMissionBehavior<CoopBattleController>()?.Session;
            AppendUseDispatch(new
            {
                requestId = useDispatchRequestId, call, method, phase = entry ? "entry" : "exit",
                tick, recordedUtc = DateTime.UtcNow.ToString("O"), threadId, sessionId = session?.InstanceId,
                identityComplete = info?.AgentId != null && info.AgentId != Guid.Empty &&
                    ReferenceEquals(info.Agent, capturedAgent) && session != null,
                inputGameKeyId, inputVirtualKey,
                inputContextId = input == null ? (int?)null : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(input),
                controllerId = session?.OwnControllerId, actorId = info?.AgentId.ToString("N"),
                originalOwner = info?.OriginalOwner, currentAuthority = info?.CurrentAuthority,
                machineId = useDispatchMachineId, pointId = useDispatchPoint.Id.Id,
                pointUserId = userInfo?.AgentId.ToString("N"), pointHasUser = user != null,
                pointHasAIUser = useDispatchPoint.HasAIUser, pointUserIsActor = ReferenceEquals(user, capturedAgent),
                sameFocusAgent = ReferenceEquals(Agent.Main, capturedAgent),
                nativeClient = GameNetwork.IsClient, nativeClientOrReplay = GameNetwork.IsClientOrReplay,
                radialMenuActive = capturedScreen?.IsRadialMenuActive,
                itemInteractionEnabled = Mission.IsMainAgentItemInteractionEnabled,
                orderMenuOpen = Mission.IsOrderMenuOpen, ableToUseMachine = capturedAgent.IsAbleToUseMachine(),
                pressed, down = input?.IsGameKeyDown(UseGameKeyId), released = input?.IsGameKeyReleased(UseGameKeyId),
                focusedObject = Describe(interaction?.CurrentFocusedObject),
                interactableObject = Describe(interaction?._currentInteractableObject),
                argumentObject = Describe(args?.OfType<UsableMissionObject>().FirstOrDefault()),
                vanillaPredicate,
                usingObject = capturedAgent.IsUsingGameObject, usedObject = Describe(capturedAgent.CurrentlyUsedGameObject),
                stop, exception = failure?.GetType().FullName
            });
        }
        catch (Exception exception)
        {
            AppendUseDispatch(new { requestId = useDispatchRequestId, call, method,
                phase = entry ? "entry" : "exit", tick, recordedUtc = DateTime.UtcNow.ToString("O"),
                observationError = exception.GetType().FullName });
        }
        return call;
    }

    [HarmonyPatch]
    [HarmonyPatchCategory("CoopSiegeInteractionDebug")]
    internal static class UseDispatchObservationPatch
    {
        internal static IEnumerable<MethodBase> TargetMethods() => new MethodBase[]
        {
            AccessTools.Method(typeof(MissionMainAgentInteractionComponent), nameof(MissionMainAgentInteractionComponent.FocusStateCheckTick)),
            AccessTools.Method(typeof(Agent), nameof(Agent.HandleStartUsingAction), new[] { typeof(UsableMissionObject), typeof(int) }),
            AccessTools.Method(typeof(Agent), nameof(Agent.UseGameObject), new[] { typeof(UsableMissionObject), typeof(int) }),
            AccessTools.Method(typeof(Agent), nameof(Agent.StopUsingGameObjectAux), new[] { typeof(bool), typeof(Agent.StopUsingGameObjectFlags) })
        };

        [HarmonyPrefix]
        internal static void Prefix(object __instance, MethodBase __originalMethod, object[] __args,
            out (SiegeInteractionDebugBehavior Observer, int Call, string RequestId) __state)
        {
            __state = default;
            try
            {
                var observer = TaleWorlds.MountAndBlade.Mission.Current?.GetMissionBehavior<SiegeInteractionDebugBehavior>();
                int call = observer?.ObserveUseDispatch(__instance, __originalMethod.Name, __args) ?? 0;
                if (call != 0) __state = (observer, call, observer.useDispatchRequestId);
            }
            catch { } // Observation must not interrupt vanilla dispatch.
        }

        [HarmonyFinalizer]
        internal static void Finalizer(object __instance, MethodBase __originalMethod, object[] __args,
            (SiegeInteractionDebugBehavior Observer, int Call, string RequestId) __state, Exception __exception)
        {
            try
            {
                __state.Observer?.ObserveUseDispatch(__instance, __originalMethod.Name, __args, __state.Call, __exception, __state.RequestId);
            }
            catch { } // Keep the original result and exception unchanged.
        }
    }

    public override void OnRemoveBehavior()
    {
        CancelRockThrow("mission_removed");
        removed = true;
        if (capturedBattleEndLogic != null)
        {
            capturedBattleEndLogic.ChangeCanCheckForEndCondition(true);
            capturedBattleEndLogic = null;
        }
        messageBroker.Unsubscribe<NetworkSiegeInteractionDebugRequest>(Handle);
        messageBroker.Unsubscribe<NetworkSiegeMachineState>(ObserveReceivedState);
        messageBroker.Unsubscribe<SiegeWeaponFired>(ObserveLocalShot);
        messageBroker.Unsubscribe<NetworkSiegeWeaponFired>(ObserveReceivedShot);
        messageBroker.Unsubscribe<AgentShoot>(ObserveRockShot);
        messageBroker.Unsubscribe<NetworkAgentShoot>(ObserveRockPacket);
        messageBroker.Unsubscribe<MissileReconstructed>(ObserveRockReconstruction);
        UnbindObserver();
        ReleaseCamera();
    }

    private void BindObserver()
    {
        var next = Mission?.GetMissionBehavior<MissionMainAgentController>()?.InteractionComponent;
        if (ReferenceEquals(next, interaction)) return;
        UnbindObserver();
        interaction = next;
        if (interaction == null) return;
        interaction.OnFocusGained += OnFocusGained;
        interaction.OnFocusLost += OnFocusLost;
    }

    private void UnbindObserver()
    {
        if (interaction != null)
        {
            interaction.OnFocusGained -= OnFocusGained;
            interaction.OnFocusLost -= OnFocusLost;
        }
        interaction = null;
        eventFocus = null;
        eventInteractable = null;
    }

    private void OnFocusGained(Agent agent, IFocusable focus, bool isInteractable)
    {
        if (agent != Mission.MainAgent) return;
        eventFocus = focus;
        eventInteractable = isInteractable;
    }

    private void OnFocusLost(Agent agent, IFocusable focus)
    {
        if (agent != Mission.MainAgent || !ReferenceEquals(eventFocus, focus)) return;
        eventFocus = null;
        eventInteractable = null;
    }

    private void ObserveLocalShot(MessagePayload<SiegeWeaponFired> payload)
    {
        int id = payload.What.Weapon.Id.Id;
        GameThread.RunSafe(() => CountShot(localShots, id));
    }

    private void ObserveReceivedShot(MessagePayload<NetworkSiegeWeaponFired> payload)
    {
        GameThread.RunSafe(() => CountShot(receivedShots, payload.What.MachineId));
    }

    private void CountShot(Dictionary<int, int> counts, int id)
    {
        if (removed || Mission != TaleWorlds.MountAndBlade.Mission.Current) return;
        counts.TryGetValue(id, out int previous);
        counts[id] = previous + 1;
    }

    private void ObserveReceivedState(MessagePayload<NetworkSiegeMachineState> payload)
    {
        GameThread.RunSafe(() =>
        {
            if (removed || Mission != TaleWorlds.MountAndBlade.Mission.Current) return;
            var message = payload.What;
            receivedStates[message.MachineId] = new
            {
                sequence = ++stateSequence, receiveTick = tick,
                message.HostEpoch, message.AuthorityRevision, message.SenderControllerId,
                message.GateState, message.LadderState, message.StoneAmmo, message.WeaponState
            };
        });
    }

    private void Handle(MessagePayload<NetworkSiegeInteractionDebugRequest> payload)
    {
        if (ModInformation.IsServer) return;
        GameThread.RunSafe(() => ApplyRequest(payload.What));
    }

    internal bool CanAcceptInputAction(string action, bool keyPressed, bool keyDown)
    {
        return (!(pressInvoked || externalInputArmed) || edgeCleared || action == "restore") ||
            (externalInputArmed && action == "arm-stop" && !keyPressed && !keyDown);
    }

    private void ApplyRequest(NetworkSiegeInteractionDebugRequest request)
    {
        var controller = Mission?.GetMissionBehavior<CoopBattleController>();
        if (removed || Mission != TaleWorlds.MountAndBlade.Mission.Current || controller == null) return;
        var session = controller.Session;
        if (session == null ||
            session.InstanceId != request.MapEventId || session.OwnControllerId != request.ControllerId ||
            string.IsNullOrEmpty(request.RequestId) || requests.Contains(request.RequestId)) return;
        var screen = ScreenManager.TopScreen as MissionScreen;
        var input = screen?.SceneLayer?.Input;
        if ((pressInvoked || externalInputArmed) && !edgeCleared && request.Action != "restore" &&
            !CanAcceptInputAction(request.Action,
                input == null || input.IsGameKeyPressed(inputGameKeyId),
                input == null || input.IsGameKeyDown(inputGameKeyId))) return;
        if (requests.Count >= 256) return;
        requests.Add(request.RequestId);
        if (RockThrowActive) CancelRockThrow("request_superseded");
        requestId = request.RequestId;
        if (status == "fixture_dismount_pending") status = "unexercised";
        BindObserver();
        var agent = Mission.MainAgent;
        if (request.Action == "dismount")
        {
            Dismount(agent);
            return;
        }
        if (request.Action == "capture")
        {
            Capture(screen, agent);
            return;
        }
        if (request.Action == "prepare-arrows")
        {
            PrepareArrowAmmo(screen, agent);
            return;
        }
        if (request.Action == "handler-throw")
        {
            ContainerProvider.TryResolve<INetworkAgentRegistry>(out var registry);
            BeginRockThrow(request, screen, agent, registry);
            return;
        }
        if (request.Action == "stage" || request.Action == "watch" || request.Action == "approach" || request.Action == "aim")
        {
            Stage(screen, agent, request.MachineId, request.StandingPointIndex, request.Action == "watch",
                request.Action == "approach" || request.Action == "aim", request.Action == "aim");
            return;
        }
        if (request.Action == "restore")
        {
            Restore(screen, agent);
            return;
        }
        if (request.Action is "man" or "handler-use" or "handler-stop" or "handler-fire" or "handler-reload")
        {
            ApplyFunctionalAction(request, screen, agent, controller.DebugSiegeMachineState);
            return;
        }
        bool externalInput = request.Action == "arm-use" || request.Action == "arm-stop";
        string action = externalInput ? request.Action.Substring(4) : request.Action;
        externalInput |= action == "fire" || action == "attack";
        if (action != "use" && action != "stop" && action != "fire" && action != "attack")
        {
            status = "unexercised_unknown_action";
            return;
        }
        inputGameKeyId = (action == "fire" || action == "attack") ? 9 : UseGameKeyId;
        pressInvoked = false;
        externalInputArmed = false;
        inputVirtualKey = 0;
        edgeObserved = false;
        edgeCleared = false;
        inputSamples.Clear();
        var focusedMachine = interaction?.CurrentFocusedMachine as MissionObject;
        var focusedObject = interaction?.CurrentFocusedObject as MissionObject;
        var machine = Mission.MissionObjects.OfType<UsableMachine>()
            .FirstOrDefault(candidate => candidate.Id.Id == request.MachineId);
        if (action == "stop" && request.MachineId == 0 && agent?.IsUsingGameObject == true)
            machine = Mission.MissionObjects.OfType<UsableMachine>().FirstOrDefault(candidate =>
                candidate.StandingPoints.Any(point => ReferenceEquals(point, agent.CurrentlyUsedGameObject)));
        observedMachineId = machine?.Id.Id ?? request.MachineId;
        bool usingTarget = agent?.IsUsingGameObject == true && machine != null &&
            machine.StandingPoints.Any(point => ReferenceEquals(point, agent.CurrentlyUsedGameObject));
        bool focusedTarget = (focusedMachine?.Id.Id == request.MachineId ||
            focusedObject?.Id.Id == request.MachineId) && interaction?._currentInteractableObject != null;
        bool actionReady = action == "fire"
            ? usingTarget && machine is RangedSiegeWeapon
            : action == "attack"
                ? capturedAgent == agent && agent != null && !agent.IsUsingGameObject
                : action == "stop" ? usingTarget : focusedTarget && agent != null && !agent.IsUsingGameObject;
        if (screen?.SceneLayer?.Input == null || agent == null || !agent.IsActive() || !actionReady)
        {
            status = "unexercised_no_focus";
            return;
        }
        if (screen.SceneLayer.Input.IsGameKeyDown(inputGameKeyId) ||
            screen.SceneLayer.Input.IsGameKeyPressed(inputGameKeyId))
        {
            status = "unexercised_input_busy";
            return;
        }
        var key = HotKeyManager.GetCategory(CombatHotKeyCategory.CategoryId)?.GetGameKey(inputGameKeyId);
        if (key?.KeyboardKey == null)
        {
            status = "unexercised_unbound_key";
            return;
        }
        inputVirtualKey = key.KeyboardKey.InputKey == InputKey.LeftMouseButton
            ? 1 : Input.GetVirtualKeyCode(key.KeyboardKey.InputKey);
        if (externalInput && (inputVirtualKey <= 0 || inputVirtualKey > 255))
        {
            status = "unexercised_unbound_key";
            return;
        }
        lock (useDispatchSamples)
        {
            useDispatchPoint = inputGameKeyId == UseGameKeyId && machine is Ballista ballista
                ? ballista.PilotStandingPoint : null;
            useDispatchRequestId = requestId;
            useDispatchThreadId = System.Threading.Thread.CurrentThread.ManagedThreadId;
            useDispatchMachineId = machine?.Id.Id ?? request.MachineId;
            useDispatchCalls = useDispatchPressedCalls = useDispatchDropped = 0;
            useDispatchSamples.Clear();
        }
        pressTick = tick;
        externalInputArmed = externalInput;
        pressInvoked = !externalInput;
        status = externalInput ? "external_input_armed" : "press_invoked_outcome_pending";
        if (!externalInput) Input.PressKey(key.KeyboardKey.InputKey);
    }

    internal static bool IsVacantCrewPoint(UsableMachine machine, StandingPoint point, Agent agent)
        => !machine.IsDeactivated && !machine.IsDisabled && !point.IsDeactivated && !point.IsDisabledForPlayers &&
            !point.IsInstantUse && agent.CanUseObject(point) && agent.ObjectHasVacantPosition(point);

    internal bool CanStartUsing(bool man, UsableMachine machine, StandingPoint point, MissionScreen screen, Agent agent)
    {
        if (!man && (!ReferenceEquals(interaction?._currentInteractableObject, point) ||
            !ReferenceEquals(interaction.CurrentFocusedMachine, machine))) return false;
        if (!Mission.IsMainAgentItemInteractionEnabled || screen.IsRadialMenuActive || Mission.IsOrderMenuOpen) return false;

        if (man)
        {
            return SiegeMachineStateReplicator.IsCrewGrantableMachine(machine) && agent.IsMine &&
                Mission.IsMainAgentObjectInteractionEnabled && !agent.IsUsingGameObject && agent.IsAbleToUseMachine() &&
                IsVacantCrewPoint(machine, point, agent);
        }

        return !machine.IsDeactivated && !machine.IsDisabled && !point.IsDeactivated && !point.IsDisabledForPlayers &&
            !point.IsDisabledForAgent(agent) && !agent.IsUsingGameObject && agent.IsAbleToUseMachine() &&
            agent.ObjectHasVacantPosition(point);
    }

    private void ApplyFunctionalAction(NetworkSiegeInteractionDebugRequest request, MissionScreen screen, Agent agent,
        ISiegeMachineStateReplicator siegeMachineState)
    {
        bool man = request.Action == "man";
        functionalAction = null;
        status = man ? "fixture_man_rejected" : "fixture_handler_rejected";
        if (capturedAgent != agent || agent == null || !agent.IsActive() || capturedScreen != screen ||
            agent.Mission != Mission || pressInvoked || externalInputArmed) return;
        var machine = Mission.MissionObjects.OfType<UsableMachine>()
            .FirstOrDefault(candidate => candidate.Id.Id == request.MachineId);
        if (machine == null) return;
        var usedPoint = agent.CurrentlyUsedGameObject as StandingPoint;
        bool usingTarget = agent.IsUsingGameObject && usedPoint != null &&
            machine.StandingPoints.Contains(usedPoint) && ReferenceEquals(usedPoint.UserAgent, agent);
        StandingPoint point;
        bool startUsing = man || request.Action == "handler-use";
        object authorityBeforeUse = null;
        if (startUsing)
        {
            if (request.StandingPointIndex < 0 || request.StandingPointIndex >= machine.StandingPoints.Count) return;
            point = machine.StandingPoints[request.StandingPointIndex];
            if (!CanStartUsing(man, machine, point, screen, agent)) return;
            if (man)
            {
                authorityBeforeUse = siegeMachineState.ObserveMachineAuthority(machine);

                // A moving seat can leave camera focus between staging and use.
                agent.TeleportToPosition(point.TranslateUser
                    ? point.GetUserFrameForAgent(agent).Origin.GetGroundVec3()
                    : point.GameEntity.GlobalPosition);
                status = "fixture_man_unreachable";
            }
            float distance = point.GetUserFrameForAgent(agent).Origin.AsVec2.DistanceSquared(agent.Position.AsVec2);
            if (!agent.CanReachAndUseObject(point, distance)) return;
        }
        else
        {
            if (!usingTarget) return;
            point = usedPoint;
            if ((request.Action == "handler-fire" || request.Action == "handler-reload") && (!(machine is RangedSiegeWeapon weapon) ||
                !ReferenceEquals(weapon.PilotAgent, agent) || !ReferenceEquals(weapon.PilotStandingPoint, point) ||
                (request.Action == "handler-fire" ? weapon.State != RangedSiegeWeapon.WeaponState.Idle :
                    weapon.State != RangedSiegeWeapon.WeaponState.WaitingAfterShooting || !weapon.AttackClickWillReload) ||
                GameNetwork.IsClientOrReplay || agent.IsInBeingStruckAction ||
                machine.IsDeactivated || machine.IsDisabled || !machine.GameEntity.IsVisibleIncludeParents())) return;
        }
        observedMachineId = machine.Id.Id;
        lock (useDispatchSamples)
        {
            useDispatchPoint = point;
            useDispatchRequestId = requestId;
            useDispatchThreadId = System.Threading.Thread.CurrentThread.ManagedThreadId;
            useDispatchMachineId = machine.Id.Id;
            useDispatchCalls = useDispatchPressedCalls = useDispatchDropped = 0;
            useDispatchSamples.Clear();
        }
        bool usingBefore = agent.IsUsingGameObject;
        // Call the installed vanilla action, without synthesizing its input or outcome.
        if (startUsing) agent.HandleStartUsingAction(point, -1);
        else if (request.Action == "handler-stop") agent.HandleStopUsingAction();
        else if (request.Action == "handler-reload") ((RangedSiegeWeapon)machine).ManualReload();
        else if (!((RangedSiegeWeapon)machine).Shoot()) return;
        if (request.Action == "handler-use" && ReferenceEquals(machine, ownedRockPile) &&
            ownedRockPile.AmmoPickUpPoints.Contains(point)) rockPickupInvoked = true;
        functionalAction = new
        {
            requestId, action = request.Action, machineId = machine.Id.Id, pointId = point.Id.Id,
            tick, usingBefore, usingAfter = agent.IsUsingGameObject, usedObject = Describe(agent.CurrentlyUsedGameObject),
            authorityBeforeUse
        };
        status = man ? "fixture_man_invoked" : "fixture_handler_invoked";
    }

    private bool RockThrowActive => rockPhase == "holding" || rockPhase == "released";

    internal object ReadRockThrow() => new
    {
        requestId = rockRequestId, phase = rockPhase, agentId = rockAgentId.ToString("N"),
        sessionId = rockSessionId, controllerId = rockControllerId, itemId = ownedRockPile?._givenItem?.StringId,
        frames = rockFrames, heldFrames = rockHeldFrames, releaseEdges = rockReleaseEdges,
        attackRelease = rockAttackRelease, ammoConsumed = rockAmmoConsumed, shotObserved = rockShotObserved,
        evidenceOverflow = rockEvidenceOverflow, transitions = rockTransitions.ToArray(),
        consumption = rockConsumption.ToArray(), projectiles = rockProjectiles.ToArray()
    };

    internal void BeginRockThrow(NetworkSiegeInteractionDebugRequest request, MissionScreen screen,
        Agent agent, INetworkAgentRegistry registry)
    {
        status = "fixture_rock_rejected";
        var controller = Mission?.GetMissionBehavior<MissionMainAgentController>();
        if (rockRequestId != null || !rockPickupInvoked || ownedRockPile == null ||
            request.MachineId != ownedRockPile.Id.Id || request.StandingPointIndex < 0 ||
            request.StandingPointIndex >= ownedRockPile.StandingPoints.Count ||
            !ReferenceEquals(useDispatchPoint, ownedRockPile.StandingPoints[request.StandingPointIndex]) ||
            !ownedRockPile.AmmoPickUpPoints.Contains(useDispatchPoint) ||
            !Mission.MissionObjects.Contains(ownedRockPile) || !capturedExtraSlotEmpty ||
            !ReferenceEquals(ownedRockPile._givenItem, ownedAmmoItem) || capturedAgent != agent ||
            agent == null || screen != capturedScreen || registry == null ||
            !registry.TryGetAgentInfo(agent, out var info) || info == null || info.AgentId == Guid.Empty ||
            !ReferenceEquals(info.Agent, agent) || !registry.IsLocallyControlled(agent)) return;
        rockRequestId = request.RequestId;
        rockSessionId = request.MapEventId;
        rockControllerId = request.ControllerId;
        rockAgentId = info.AgentId;
        rockAuthorityRevision = info.AuthorityRevision;
        rockController = controller;
        rockPhase = "holding";
        rockClock.Restart();
        if (!CanDriveRockThrow(controller, registry) || !HasOwnedRock(agent) ||
            agent.GetCurrentActionStage(0) != Agent.ActionStage.None ||
            agent.GetCurrentActionStage(1) != Agent.ActionStage.None ||
            (agent.MovementFlags & Agent.MovementControlFlag.AttackMask) != 0)
        {
            CancelRockThrow("baseline_rejected");
            return;
        }
        status = "fixture_rock_armed";
    }

    private bool HasOwnedRock(Agent agent)
    {
        var extra = agent.Equipment[EquipmentIndex.ExtraWeaponSlot];
        return !extra.IsEmpty && ReferenceEquals(extra.Item, ownedAmmoItem) && extra.Amount == 1 &&
            extra.CurrentUsageItem?.IsConsumable == true && extra.CurrentUsageItem.IsRangedWeapon &&
            agent.GetPrimaryWieldedItemIndex() == EquipmentIndex.ExtraWeaponSlot;
    }

    internal bool CanDriveRockThrow(MissionMainAgentController controller, INetworkAgentRegistry registry)
    {
        var session = Mission?.GetMissionBehavior<CoopBattleController>()?.Session;
        var agent = capturedAgent;
        return !removed && RockThrowActive && requestId == rockRequestId &&
            Mission != null && ReferenceEquals(Mission, TaleWorlds.MountAndBlade.Mission.Current) &&
            !Mission.IsMissionEnding && !Mission.MissionEnded && session?.InstanceId == rockSessionId &&
            session.OwnControllerId == rockControllerId && agent != null && ReferenceEquals(agent, Mission.MainAgent) &&
            ReferenceEquals(agent.Mission, Mission) && agent.IsActive() && !agent.IsAIControlled &&
            agent.MountAgent == null && !agent.IsUsingGameObject && agent.CombatActionsEnabled &&
            (agent.GetAgentFlags() & AgentFlag.CanAttack) != 0 && !pressInvoked && !externalInputArmed &&
            controller != null && ReferenceEquals(controller, rockController) && ReferenceEquals(controller.Mission, Mission) &&
            ReferenceEquals(controller, Mission.GetMissionBehavior<MissionMainAgentController>()) &&
            !controller.IsDisabled && controller._activated && capturedScreen != null &&
            ReferenceEquals(capturedScreen, ScreenManager.TopScreen) && ReferenceEquals(capturedScreen, controller.MissionScreen) &&
            !capturedScreen.IsCheatGhostMode && !capturedScreen.IsPhotoModeEnabled && !capturedScreen.MouseVisible &&
            !capturedScreen.IsRadialMenuActive && !Mission.IsOrderMenuOpen &&
            registry != null && registry.IsLocallyControlled(agent) && registry.TryGetAgentInfo(agent, out var info) &&
            info != null && ReferenceEquals(info.Agent, agent) && info.AgentId == rockAgentId && info.CurrentAuthority == rockControllerId &&
            info.AuthorityRevision == rockAuthorityRevision;
    }

    internal void TickRockThrow(MissionMainAgentController controller, INetworkAgentRegistry registry)
    {
        if (!RockThrowActive) return;
        if (!CanDriveRockThrow(controller, registry) || ownedRockPile == null ||
            !Mission.MissionObjects.Contains(ownedRockPile) || !ReferenceEquals(ownedRockPile._givenItem, ownedAmmoItem) ||
            (!HasOwnedRock(capturedAgent) && !(rockReleaseEdges == 1 && rockAmmoConsumed &&
                (capturedAgent.Equipment[EquipmentIndex.ExtraWeaponSlot].IsEmpty ||
                 (ReferenceEquals(capturedAgent.Equipment[EquipmentIndex.ExtraWeaponSlot].Item, ownedAmmoItem) &&
                  capturedAgent.Equipment[EquipmentIndex.ExtraWeaponSlot].Amount == 0)))))
        {
            CancelRockThrow("identity_or_equipment_rejected");
            return;
        }
        var agent = capturedAgent;
        var flags = agent.MovementFlags;
        var attack = AdvanceRockThrow(agent.GetCurrentActionStage(0), agent.GetCurrentActionStage(1),
            flags, agent.AttackDirectionToMovementFlag(agent.GetAttackDirection()), rockClock.ElapsedMilliseconds);
        if (attack != 0)
        {
            agent.MovementFlags = flags | attack;
            rockAppliedAttack = attack;
        }
    }

    internal Agent.MovementControlFlag AdvanceRockThrow(Agent.ActionStage first, Agent.ActionStage second,
        Agent.MovementControlFlag flags, Agent.MovementControlFlag attack, long elapsedMilliseconds)
    {
        if (!RockThrowActive) return 0;
        if (++rockFrames > 600 || elapsedMilliseconds >= 10000 || elapsedMilliseconds < 0 ||
            (flags & Agent.MovementControlFlag.AttackMask) != 0)
        {
            CancelRockThrow("budget_or_control_rejected");
            return 0;
        }
        bool ready = first == Agent.ActionStage.AttackReady || first == Agent.ActionStage.AttackQuickReady ||
            second == Agent.ActionStage.AttackReady || second == Agent.ActionStage.AttackQuickReady;
        bool release = first == Agent.ActionStage.AttackRelease || second == Agent.ActionStage.AttackRelease;
        if (rockPhase == "holding")
        {
            if (ready && rockHeldFrames > 0)
            {
                rockPhase = "released";
                rockReleaseEdges++;
                rockReleaseFrame = rockFrames;
                rockTransitions.Add(new { frame = rockFrames, stage = "ready_release_edge", first, second, flags });
            }
            else if (first == Agent.ActionStage.None && second == Agent.ActionStage.None && attack != 0 &&
                (attack & ~Agent.MovementControlFlag.AttackMask) == 0)
            {
                if (rockHeldFrames++ == 0)
                    rockTransitions.Add(new { frame = rockFrames, stage = "post_controller_hold", flags = flags | attack });
                return attack;
            }
            else CancelRockThrow("unexpected_stage_rejected");
        }
        else if (release && rockFrames > rockReleaseFrame && !rockAttackRelease)
        {
            rockAttackRelease = true;
            rockTransitions.Add(new { frame = rockFrames, stage = "native_attack_release", first, second, flags });
        }
        else if (!ready && !release && (first != Agent.ActionStage.None || second != Agent.ActionStage.None))
            CancelRockThrow("unexpected_stage_rejected");
        if (rockPhase == "released" && rockAttackRelease && rockAmmoConsumed && rockShotObserved)
        {
            rockPhase = "completed";
            status = "fixture_rock_completed";
        }
        return 0;
    }

    private void CancelRockThrow(string reason)
    {
        if (!RockThrowActive) return;
        rockPhase = "failed";
        status = "fixture_rock_" + reason;
        rockTransitions.Add(new { frame = rockFrames, stage = reason });
        ReleaseRockFlag();
    }

    internal void ReleaseRockFlag()
    {
        var applied = rockAppliedAttack;
        rockAppliedAttack = 0;
        if (applied == 0 || capturedAgent == null || capturedAgent.Mission != Mission || !capturedAgent.IsActive()) return;
        capturedAgent.MovementFlags &= ~applied;
    }

    [HarmonyPatch(typeof(MissionMainAgentController), nameof(MissionMainAgentController.OnPreMissionTick))]
    [HarmonyPatchCategory("CoopSiegeInteractionDebug")]
    internal static class RockThrowControllerPatch
    {
        [HarmonyPrefix]
        internal static void Prefix(MissionMainAgentController __instance)
        {
            try
            {
                var observer = TaleWorlds.MountAndBlade.Mission.Current?.GetMissionBehavior<SiegeInteractionDebugBehavior>();
                // Release our previous flag before vanilla rebuilds this frame's controls.
                if (observer != null && ReferenceEquals(observer.rockController, __instance)) observer.ReleaseRockFlag();
            }
            catch { } // Never prevent vanilla controller execution.
        }

        [HarmonyPostfix]
        internal static void Postfix(MissionMainAgentController __instance)
        {
            var observer = TaleWorlds.MountAndBlade.Mission.Current?.GetMissionBehavior<SiegeInteractionDebugBehavior>();
            try
            {
                if (observer?.RockThrowActive != true) return;
                ContainerProvider.TryResolve<INetworkAgentRegistry>(out var registry);
                observer.TickRockThrow(__instance, registry);
            }
            catch { observer?.CancelRockThrow("controller_rejected"); }
        }
    }

    [HarmonyPatch]
    [HarmonyPatchCategory("CoopSiegeInteractionDebug")]
    internal static class RockConsumptionObservationPatch
    {
        internal static IEnumerable<MethodBase> TargetMethods() => new[]
        {
            AccessTools.Method(typeof(Agent), nameof(Agent.OnWeaponAmmoConsume)),
            AccessTools.Method(typeof(Agent), nameof(Agent.OnWeaponAmountChange))
        };

        [HarmonyPrefix]
        internal static void Prefix(Agent __instance, EquipmentIndex slotIndex,
            out (SiegeInteractionDebugBehavior Observer, string Request, short Amount) __state)
        {
            __state = default;
            try
            {
                var observer = TaleWorlds.MountAndBlade.Mission.Current?.GetMissionBehavior<SiegeInteractionDebugBehavior>();
                if (observer?.RockThrowActive != true || observer.capturedAgent != __instance ||
                    slotIndex != EquipmentIndex.ExtraWeaponSlot || observer.rockReleaseEdges != 1) return;
                var weapon = __instance.Equipment[slotIndex];
                if (!weapon.IsEmpty && ReferenceEquals(weapon.Item, observer.ownedAmmoItem))
                    __state = (observer, observer.rockRequestId, weapon.Amount);
            }
            catch { } // Observe the native callback without changing it.
        }

        [HarmonyPostfix]
        internal static void Postfix(Agent __instance, EquipmentIndex slotIndex, MethodBase __originalMethod,
            (SiegeInteractionDebugBehavior Observer, string Request, short Amount) __state)
        {
            try
            {
                var observer = __state.Observer;
                if (observer == null || observer.rockRequestId != __state.Request || !observer.RockThrowActive) return;
                var weapon = __instance.Equipment[slotIndex];
                if (!weapon.IsEmpty && !ReferenceEquals(weapon.Item, observer.ownedAmmoItem)) return;
                int after = weapon.IsEmpty ? 0 : weapon.Amount;
                observer.rockAmmoConsumed |= __state.Amount == 1 && after == 0;
                observer.AppendRockEvidence(observer.rockConsumption, new
                {
                    requestId = __state.Request, method = __originalMethod.Name, before = __state.Amount, after,
                    frame = observer.rockFrames, utc = DateTime.UtcNow.ToString("O")
                });
            }
            catch { } // Preserve the original callback result.
        }
    }

    private void AppendRockEvidence(List<object> observations, object observation)
    {
        if (observations.Count < 32) observations.Add(observation);
        else rockEvidenceOverflow = true;
    }

    private bool CanObserveRockAgent(Guid agentId)
    {
        return !removed && Mission != null && ReferenceEquals(Mission, TaleWorlds.MountAndBlade.Mission.Current) &&
            (watchedAgentId == agentId || rockAgentId == agentId);
    }

    private void ObserveRockShot(MessagePayload<AgentShoot> payload)
    {
        var shot = payload.What;
        GameThread.RunSafe(() =>
        {
            if (!CanObserveRockAgent(rockAgentId) || !RockThrowActive || shot.Agent != capturedAgent ||
                rockReleaseEdges != 1 || !ReferenceEquals(shot.MissionWeapon.Item, ownedAmmoItem)) return;
            rockShotObserved = true;
            AppendRockEvidence(rockProjectiles, new { kind = "owner_shot", agentId = rockAgentId.ToString("N"),
                requestId = rockRequestId, itemId = shot.MissionWeapon.Item.StringId,
                missileIndex = shot.MissileIndex, frame = rockFrames, utc = DateTime.UtcNow.ToString("O") });
        });
    }

    private void ObserveRockPacket(MessagePayload<NetworkAgentShoot> payload)
    {
        var shot = payload.What;
        GameThread.RunSafe(() =>
        {
            if (!CanObserveRockAgent(shot.AgentId)) return;
            AppendRockEvidence(rockProjectiles, new { kind = "peer_packet", agentId = shot.AgentId.ToString("N"),
                itemId = shot.MissileItemId, shotSequence = shot.ShotSequence,
                frame = tick, utc = DateTime.UtcNow.ToString("O") });
        });
    }

    private void ObserveRockReconstruction(MessagePayload<MissileReconstructed> payload)
    {
        var shot = payload.What;
        GameThread.RunSafe(() =>
        {
            if (!CanObserveRockAgent(shot.AgentId)) return;
            AppendRockEvidence(rockProjectiles, new { kind = "peer_reconstruction", agentId = shot.AgentId.ToString("N"),
                itemId = shot.MissileItemId, shotSequence = shot.ShotSequence,
                frame = tick, utc = DateTime.UtcNow.ToString("O") });
        });
    }

    private void Dismount(Agent agent)
    {
        dismountAgent = null;
        if (agent == null || !agent.IsActive() || agent.IsUsingGameObject)
        {
            status = "fixture_dismount_rejected";
            return;
        }
        if (agent.MountAgent == null)
        {
            status = "fixture_dismounted";
            return;
        }
        var controller = Mission?.GetMissionBehavior<MissionMainAgentController>();
        if (controller == null)
        {
            status = "fixture_dismount_rejected";
            return;
        }
        dismountAgent = agent;
        status = "fixture_dismount_pending";
        // Let the player controller retain braking until it can dismount.
        controller._autoDismountModeActive = true;
    }

    private void UpdateDismount()
    {
        if (dismountAgent == null) return;
        if (!dismountAgent.IsActive() || dismountAgent.IsUsingGameObject)
        {
            if (status == "fixture_dismount_pending") status = "fixture_dismount_rejected";
            dismountAgent = null;
        }
        else if (dismountAgent.MountAgent == null)
        {
            if (status == "fixture_dismount_pending") status = "fixture_dismounted";
            dismountAgent = null;
        }
    }

    private void Capture(MissionScreen screen, Agent agent)
    {
        captureFailureReason = null;
        if (RejectCapture(capturedAgent != null, "already_captured") ||
            RejectCapture(screen?.CombatCamera == null, "combat_camera_missing") ||
            RejectCapture(agent == null, "agent_missing") ||
            RejectCapture(!agent.IsActive(), "agent_inactive") ||
            RejectCapture(agent.IsUsingGameObject, "agent_using_object") ||
            RejectCapture(agent.MountAgent != null, "agent_mounted")) return;
        if (RejectCapture(!HoldBattleEnd(Mission?.GetMissionBehavior<BattleEndLogic>(),
                Mission?.GetMissionBehavior<CoopBattleController>()?.DebugEndConditionHoldReleased == true),
                "battle_end_not_ready")) return;
        capturedAgent = agent;
        capturedPosition = agent.Position;
        capturedLookDirection = agent.LookDirection;
        capturedScreen = screen;
        capturedCamera = screen.CustomCamera;
        capturedCameraBearing = screen.CameraBearing;
        capturedCameraElevation = screen.CameraElevation;
        nativeCameraStaged = false;
        nativeAimTarget = null;
        fixtureRestored = false;
        previousMainHand = agent.GetPrimaryWieldedItemIndex();
        previousMainHandItem = previousMainHand == EquipmentIndex.None ? null : agent.Equipment[previousMainHand].Item;
        capturedExtraSlotEmpty = agent.Equipment[EquipmentIndex.ExtraWeaponSlot].IsEmpty;
        ownedForkItem = null;
        ownedAmmoItem = null;
        ownedRockPile = null;
        rockPickupInvoked = false;
        rockRequestId = null;
        rockPhase = "unarmed";
        rockFrames = rockHeldFrames = rockReleaseEdges = rockReleaseFrame = 0;
        rockAttackRelease = rockAmmoConsumed = rockShotObserved = false;
        rockTransitions.Clear();
        rockConsumption.Clear();
        preparedArrowSlot = EquipmentIndex.None;
        preparedArrowItem = null;
        preparedArrowModifier = null;
        preparedArrowAmount = 0;
        observerFrame = null;
        status = "fixture_captured";
    }

    internal void PrepareArrowAmmo(MissionScreen screen, Agent agent)
    {
        status = "fixture_arrow_prepare_rejected";
        if (capturedAgent == null || capturedAgent != agent || screen == null || screen != capturedScreen ||
            Mission != TaleWorlds.MountAndBlade.Mission.Current || agent.Mission != Mission ||
            !agent.IsActive() || agent.IsUsingGameObject || agent.MountAgent != null ||
            pressInvoked || externalInputArmed || preparedArrowSlot != EquipmentIndex.None ||
            !AgentEquipmentData.HasSafeWeaponSlots(agent.Equipment)) return;
        var slots = Enumerable.Range((int)EquipmentIndex.WeaponItemBeginSlot, (int)EquipmentIndex.ExtraWeaponSlot)
            .Select(index => (EquipmentIndex)index)
            .Where(slot => agent.Equipment[slot].CurrentUsageItem?.WeaponClass == WeaponClass.Arrow ||
                agent.Equipment[slot].CurrentUsageItem?.WeaponClass == WeaponClass.Bolt).ToArray();
        if (slots.Length != 1) return;
        var weapon = agent.Equipment[slots[0]];
        if (weapon.Item == null || weapon.CurrentUsageItem.WeaponClass != WeaponClass.Arrow ||
            weapon.ModifiedMaxAmount <= 1 || weapon.Amount != weapon.ModifiedMaxAmount) return;
        preparedArrowSlot = slots[0];
        preparedArrowItem = weapon.Item;
        preparedArrowModifier = weapon.ItemModifier;
        preparedArrowAmount = weapon.Amount;
        // This reversible deficit is setup; only the barrel's native tick counts as restocking.
        agent.SetWeaponAmountInSlot(preparedArrowSlot, (short)(preparedArrowAmount - 1), enforcePrimaryItem: true);
        status = agent.Equipment[preparedArrowSlot].Amount == preparedArrowAmount - 1
            ? "fixture_arrow_deficit_prepared" : "fixture_arrow_prepare_mismatch";
    }

    internal bool RestoreArrowAmmo(Agent agent)
    {
        if (preparedArrowSlot == EquipmentIndex.None) return true;
        if (agent == null || agent != capturedAgent || !AgentEquipmentData.HasSafeWeaponSlots(agent.Equipment)) return false;
        var weapon = agent.Equipment[preparedArrowSlot];
        if (!ReferenceEquals(weapon.Item, preparedArrowItem) || !ReferenceEquals(weapon.ItemModifier, preparedArrowModifier) ||
            weapon.CurrentUsageItem?.WeaponClass != WeaponClass.Arrow || weapon.ModifiedMaxAmount != preparedArrowAmount ||
            (weapon.Amount != preparedArrowAmount && weapon.Amount != preparedArrowAmount - 1)) return false;
        if (weapon.Amount != preparedArrowAmount)
            agent.SetWeaponAmountInSlot(preparedArrowSlot, preparedArrowAmount, enforcePrimaryItem: true);
        return agent.Equipment[preparedArrowSlot].Amount == preparedArrowAmount;
    }

    internal bool RejectCapture(bool rejected, string reason)
    {
        if (!rejected) return false;
        captureFailureReason = reason;
        status = "fixture_capture_rejected";
        return true;
    }

    internal bool CanHoldBattleEnd(BattleEndLogic logic, bool deploymentHoldReleased)
    {
        return !removed && Mission != null && ReferenceEquals(Mission, TaleWorlds.MountAndBlade.Mission.Current) &&
            logic != null && ReferenceEquals(logic.Mission, Mission) && deploymentHoldReleased &&
            !Mission.IsMissionEnding && !Mission.MissionEnded &&
            !logic._isEnemySideRetreating && !logic._isEnemySideDepleted &&
            !logic._isPlayerSideRetreating && !logic._isPlayerSideDepleted && !logic._isEnemyDefenderPulledBack &&
            (capturedBattleEndLogic == null ? logic._canCheckForEndCondition :
                ReferenceEquals(capturedBattleEndLogic, logic) && !logic._canCheckForEndCondition);
    }

    internal bool HoldBattleEnd(BattleEndLogic logic, bool deploymentHoldReleased)
    {
        if (!CanHoldBattleEnd(logic, deploymentHoldReleased)) return false;
        if (capturedBattleEndLogic == null)
        {
            // Preserve the enabled switch until mission removal, including pose restore and recapture.
            capturedBattleEndLogic = logic;
            logic.ChangeCanCheckForEndCondition(false);
        }
        return true;
    }

    private void Stage(MissionScreen screen, Agent agent, int machineId, int pointIndex, bool watchOnly, bool nativeCamera = false, bool reaimOnly = false)
    {
        if (reaimOnly && (!nativeCameraStaged || observedMachineId != machineId))
        {
            status = "fixture_stage_rejected";
            return;
        }
        observedMachineId = machineId;
        nativeAimTarget = null;
        var machine = Mission.MissionObjects.OfType<UsableMachine>()
            .FirstOrDefault(candidate => candidate.Id.Id == machineId);
        if (capturedAgent != agent || agent == null || !agent.IsActive() || agent.IsUsingGameObject ||
            screen != capturedScreen || machine == null || pointIndex < 0 ||
            pointIndex >= machine.StandingPoints.Count ||
            !ReferenceEquals(screen.CustomCamera, stagingCamera ?? capturedCamera))
        {
            status = "fixture_stage_rejected";
            return;
        }
        var point = machine.StandingPoints[pointIndex];
        if (!watchOnly && machine is StonePile rockPile && !(machine is SiegeMachineStonePile))
        {
            if (!capturedExtraSlotEmpty || !agent.Equipment[EquipmentIndex.ExtraWeaponSlot].IsEmpty ||
                rockPile._givenItem == null || !rockPile.AmmoPickUpPoints.Contains(point))
            {
                status = "fixture_rock_baseline_rejected";
                return;
            }
            ownedRockPile = rockPile;
            ownedAmmoItem = rockPile._givenItem;
        }
        if (!watchOnly && machine is SiegeMachineStonePile)
        {
            var suppliers = Mission.MissionObjects.OfType<Mangonel>()
                .Where(weapon => weapon.AmmoPickUpPoints.Contains(point)).ToArray();
            if (suppliers.Length != 1 || !capturedExtraSlotEmpty ||
                !agent.Equipment[EquipmentIndex.ExtraWeaponSlot].IsEmpty || suppliers[0].OriginalMissileItem == null)
            {
                status = "fixture_ammo_baseline_rejected";
                return;
            }
            ownedAmmoItem = suppliers[0].OriginalMissileItem;
        }
        if (!watchOnly && machine is SiegeLadder ladder && ReferenceEquals(point, ladder._forkPickUpStandingPoint))
        {
            if (!capturedExtraSlotEmpty || !agent.Equipment[EquipmentIndex.ExtraWeaponSlot].IsEmpty || ladder._forkItem == null)
            {
                status = "fixture_fork_baseline_rejected";
                return;
            }
            ownedForkItem = ladder._forkItem;
        }
        if (reaimOnly && !(machine is CastleGate || machine is ArrowBarrel ||
            (machine is Ballista ballista && ReferenceEquals(point, ballista.PilotStandingPoint))))
        {
            status = "fixture_stage_rejected";
            return;
        }
        var position = reaimOnly ? agent.Position : point.GetUserFrameForAgent(agent).Origin.GetGroundVec3();
        if (nativeCamera)
        {
            if (capturedCamera != null || agent.MountAgent != null)
            {
                status = "fixture_stage_rejected";
                return;
            }
            ReleaseCamera();
            var direction = point.GetUserFrameForAgent(agent).Rotation.f;
            if (machine is StonePile || machine is ArrowBarrel || machine is Ballista || machine is CastleGate)
            {
                try
                {
                    var nativeTarget = GetStagingTarget(machine, position, false, true, point);
                    var eyeHeight = (agent.Monster.StandingEyeHeight + 0.2f) * agent.AgentScale;
                    direction = GetNativeStagingDirection(position, eyeHeight, nativeTarget);
                    if (!(direction.LengthSquared >= 0.5f))
                        throw new InvalidOperationException("Native target is invalid or coincides with the player eye.");
                }
                catch (Exception exception)
                {
                    nativeAimTarget = new { target = nativeAimTarget, error = exception.Message };
                    status = "fixture_native_target_unavailable";
                    return;
                }
            }
            if (machine is ArrowBarrel)
            {
                var bowSlot = Enumerable.Range(0, (int)EquipmentIndex.NumAllWeaponSlots)
                    .Select(index => (EquipmentIndex)index)
                    .Where(slot => agent.Equipment[slot].Item?.PrimaryWeapon?.WeaponClass == WeaponClass.Bow)
                    .DefaultIfEmpty(EquipmentIndex.None).First();
                if (bowSlot == EquipmentIndex.None || agent.GetOffhandWieldedItemIndex() != EquipmentIndex.None)
                {
                    status = "fixture_bow_unavailable";
                    return;
                }
                agent.TryToWieldWeaponInSlot(bowSlot, Agent.WeaponWieldActionType.WithAnimationUninterruptible, false);
            }
            if (!reaimOnly) agent.TeleportToPosition(position);
            agent.LookDirection = direction;
            screen.CameraBearing = direction.RotationZ;
            screen.CameraElevation = direction.RotationX;
            nativeCameraStaged = true;
            status = "fixture_staged_native_focus_pending";
            // The settled barrel reaim uses the owned eye-height camera below wall fixtures.
            if (!reaimOnly || !(machine is ArrowBarrel)) return;
        }
        if (stagingCamera == null)
        {
            stagingCamera = Camera.CreateCamera();
            stagingCamera.FillParametersFrom(screen.CombatCamera);
        }
        Vec3 target;
        try
        {
            target = GetStagingTarget(machine, point.GameEntity.GlobalPosition, watchOnly, nativeCamera, point);
        }
        catch (InvalidOperationException exception)
        {
            nativeAimTarget = new { error = exception.Message };
            status = "fixture_target_unavailable";
            return;
        }
        if (!watchOnly && !reaimOnly) agent.TeleportToPosition(position);
        var eye = watchOnly ? target + new Vec3(3f, 3f, 2f) : position + (Vec3.Up * 1.6f);
        if (reaimOnly && machine is ArrowBarrel barrel)
        {
            try
            {
                eye = GetArrowCameraEye(barrel, eye, target);
            }
            catch (InvalidOperationException exception)
            {
                nativeAimTarget = new { target = nativeAimTarget, error = exception.Message };
                ReleaseCamera();
                status = "fixture_target_unavailable";
                return;
            }
        }
        observerFrame = null;
        if (watchOnly && watchedAgentId.HasValue)
        {
            if (!ContainerProvider.TryResolve<INetworkAgentRegistry>(out var registry) ||
                !registry.TryGetAgentInfo(watchedAgentId.Value, out var info) || info?.Agent == null ||
                info.AgentId != watchedAgentId.Value || ReferenceEquals(info.Agent, agent) ||
                !ReferenceEquals(info.Agent.Mission, Mission) || !info.Agent.IsActive())
            {
                observerFrame = new { agentId = watchedAgentId.Value.ToString("N"), tick,
                    rejectionReason = "actor_identity_or_activity_unavailable", visualEntityAvailable = (bool?)null,
                    lookDirection = DescribePosition(null), horizontalLookLengthSquared = (float?)null };
                ReleaseCamera();
                status = "fixture_observer_actor_unavailable";
                return;
            }
            var actor = info.Agent;
            if (actor.AgentVisuals?.GetEntity() == null)
            {
                observerFrame = new { agentId = info.AgentId.ToString("N"), tick,
                    rejectionReason = "visual_entity_unavailable", visualEntityAvailable = false,
                    lookDirection = DescribePosition(null), horizontalLookLengthSquared = (float?)null };
                ReleaseCamera();
                status = "fixture_observer_actor_unavailable";
                return;
            }
            target = actor.Position + (Vec3.Up * actor.AgentScale);
            var lookDirection = actor.LookDirection;
            var behind = lookDirection;
            behind.z = 0f;
            if (behind.LengthSquared < 0.5f)
            {
                observerFrame = new { agentId = info.AgentId.ToString("N"), tick,
                    rejectionReason = "horizontal_look_too_short", visualEntityAvailable = true,
                    lookDirection = DescribePosition(lookDirection), horizontalLookLengthSquared = behind.LengthSquared };
                ReleaseCamera();
                status = "fixture_observer_actor_unavailable";
                return;
            }
            eye = target - (behind.NormalizedCopy() * 3f) + (Vec3.Up * 0.8f);
            observerFrame = new { agentId = info.AgentId.ToString("N"), info.OriginalOwner,
                actorPosition = DescribePosition(actor.Position), target = DescribePosition(target), eye = DescribePosition(eye) };
        }
        var up = Math.Abs(Vec3.DotProduct((target - eye).NormalizedCopy(), Vec3.Up)) > 0.99f
            ? new Vec3(0f, 1f, 0f) : Vec3.Up;
        stagingCamera.LookAt(eye, target, up);
        stagingCamera.SetFovVertical(65f * MathF.PI / 180f, TaleWorlds.Engine.Screen.AspectRatio, 0.065f, 12500f);
        screen.CustomCamera = stagingCamera;
        status = watchOnly ? "fixture_observer_camera_staged" : "fixture_staged_native_focus_pending";
    }

    internal static Vec3 GetNativeStagingDirection(Vec3 userPosition, float eyeHeight, Vec3 targetCenter)
    {
        return (targetCenter - (userPosition + (Vec3.Up * eyeHeight))).NormalizedCopy();
    }

    private Vec3 GetArrowCameraEye(ArrowBarrel barrel, Vec3 eye, Vec3 target)
    {
        var direction = (target - eye).NormalizedCopy();
        if (!(direction.LengthSquared >= 0.5f) || Mission.Scene == null || !barrel.GameEntity.IsValid ||
            !Mission.Scene.FocusRayCastForFixedPhysics(eye, target, out float distance, out Vec3 hitPoint,
                out WeakGameEntity hit, 0.01f, unchecked((BodyFlags)(-251707585))) ||
            !hit.IsValid || hit.Pointer != barrel.GameEntity.Pointer ||
            float.IsNaN(distance) || float.IsInfinity(distance) || distance <= 0f || distance > (target - eye).Length)
            throw new InvalidOperationException("The current barrel surface is not on the clear camera ray.");

        // Keep the ray origin between vanilla's 0.2m focus radius and 0.4m wide-ray offset.
        var advance = Math.Max(0f, distance - 0.3f) / (1f + direction.AsVec2.Length);
        var cameraEye = eye + (direction * advance);
        nativeAimTarget = new
        {
            requestId, tick, recordedUtc = DateTime.UtcNow, machineId = barrel.Id.Id,
            target = DescribePosition(target), surface = DescribePosition(hitPoint), surfaceDistance = distance,
            cameraEye = DescribePosition(cameraEye), cameraAdvance = advance
        };
        return cameraEye;
    }

    internal Vec3 GetStagingTarget(UsableMachine machine, Vec3 standingPointPosition, bool watchOnly, bool nativeCamera = false,
        StandingPoint standingPoint = null)
    {
        if (!watchOnly && machine is SiegeLadder ladder)
        {
            if (standingPoint == null || !ladder.StandingPoints.Contains(standingPoint))
                throw new InvalidOperationException("The ladder target requires its exact current standing point.");
            var fork = ReferenceEquals(standingPoint, ladder._forkPickUpStandingPoint);
            var body = fork ? ladder._forkEntity : ladder._ladderBodyObject;
            if (body == null || !body.GameEntity.IsValid || (body.GameEntity.BodyFlag & BodyFlags.Disabled) != 0)
                throw new InvalidOperationException("The selected ladder action has no enabled collision body.");
            var target = body.GameEntity.ComputeGlobalPhysicsBoundingBoxCenter();
            if (new[] { target.x, target.y, target.z }.Any(value => float.IsNaN(value) || float.IsInfinity(value)))
                throw new InvalidOperationException("The selected ladder body has invalid world bounds.");
            nativeAimTarget = new
            {
                requestId, tick, recordedUtc = DateTime.UtcNow, machineId = ladder.Id.Id,
                standingPointId = standingPoint.Id.Id, bodyId = body.Id.Id,
                bodyPointer = body.GameEntity.Pointer.ToUInt64().ToString("X16"),
                ladderAction = fork ? "fork" : "movement", target = DescribePosition(target)
            };
            return target;
        }
        if (nativeCamera && !watchOnly && (machine is StonePile || machine is ArrowBarrel))
        {
            // Render bounds can change independently of the pickup's focus collision.
            var physicsTarget = machine.GameEntity.ComputeGlobalPhysicsBoundingBoxCenter();
            nativeAimTarget = new
            {
                requestId, tick, recordedUtc = DateTime.UtcNow, machineId = machine.Id.Id,
                target = DescribePosition(physicsTarget)
            };
            return physicsTarget;
        }
        var mangonel = machine as Mangonel;
        if (!watchOnly && ((nativeCamera && machine is Ballista) ||
            (mangonel != null && standingPoint != null &&
                (ReferenceEquals(standingPoint, mangonel.PilotStandingPoint) ||
                    ReferenceEquals(standingPoint, mangonel.LoadAmmoStandingPoint)))))
        {
            var ballista = machine as Ballista;
            var body = ballista != null ? ballista.ballistaBody : mangonel._body;
            if (body == null || !body.GameEntity.IsValid)
                throw new InvalidOperationException("The current ranged siege weapon has no resolved body.");
            var min = body.GameEntity.GlobalBoxMin;
            var max = body.GameEntity.GlobalBoxMax;
            var bodyTarget = body.GameEntity.ComputeGlobalPhysicsBoundingBoxCenter();
            nativeAimTarget = new
            {
                requestId, tick, recordedUtc = DateTime.UtcNow, machineId = machine.Id.Id, bodyId = body.Id.Id,
                bodyName = body.GameEntity.Name, bodyTag = ballista != null ? ballista.BodyTag : "body",
                min = DescribePosition(min), max = DescribePosition(max), target = DescribePosition(bodyTarget),
                ancestors = DescribeAncestors(body.GameEntity)
            };
            if (new[] { min.x, min.y, min.z, max.x, max.y, max.z, bodyTarget.x, bodyTarget.y, bodyTarget.z }
                    .Any(value => float.IsNaN(value) || float.IsInfinity(value)) ||
                min.x > max.x || min.y > max.y || min.z > max.z || (max - min).LengthSquared < 0.0001f)
                throw new InvalidOperationException("The resolved ranged siege body has invalid world bounds.");
            return bodyTarget;
        }
        if (watchOnly || !(machine is CastleGate gate)) return standingPointPosition;
        if (gate.State == CastleGate.GateState.Open)
        {
            // The root bounds enclose empty space between the animated open leaves.
            return GetOpenGateTarget(gate, new[] { gate._agentColliderRight, gate._agentColliderLeft }
                .Where(body => body != null).Select(body => body.WeakEntity), standingPointPosition);
        }
        // Gate standing-point origins can lie directly beneath the player's feet.
        var bounds = gate.ComputeGlobalPhysicsBoundingBoxMinMax();
        var gateTarget = (bounds.Item1 + bounds.Item2) * 0.5f;
        if (nativeCamera)
        {
            nativeAimTarget = new
            {
                requestId, tick, recordedUtc = DateTime.UtcNow, machineId = machine.Id.Id,
                target = DescribePosition(gateTarget)
            };
        }
        return gateTarget;
    }

    internal Vec3 GetOpenGateTarget(CastleGate gate, IEnumerable<WeakGameEntity> collisionBodies, Vec3 standingPointPosition)
    {
        var bodies = collisionBodies.Where(body => body.IsValid && (body.BodyFlag & BodyFlags.Disabled) == 0)
            .Select(body => new { body, center = body.ComputeGlobalPhysicsBoundingBoxCenter() })
            .Where(target => new[] { target.center.x, target.center.y, target.center.z }
                .All(value => !float.IsNaN(value) && !float.IsInfinity(value)))
            .OrderBy(target => (target.center - standingPointPosition).LengthSquared).ToArray();
        if (bodies.Length == 0)
            throw new InvalidOperationException("The open gate has no valid enabled collision body.");
        var selected = bodies[0];
        nativeAimTarget = new
        {
            requestId, tick, recordedUtc = DateTime.UtcNow, machineId = gate.Id.Id,
            bodyPointer = selected.body.Pointer.ToUInt64().ToString("X16"),
            target = DescribePosition(selected.center)
        };
        return selected.center;
    }

    private void Restore(MissionScreen screen, Agent agent)
    {
        CancelRockThrow("restoration");
        if (capturedAgent == null || capturedAgent != agent || screen != capturedScreen ||
            !agent.IsActive() || agent.IsUsingGameObject ||
            !ReferenceEquals(screen.CustomCamera, stagingCamera ?? capturedCamera))
        {
            status = "fixture_restore_rejected";
            return;
        }
        if (externalInputArmed)
        {
            if (screen.SceneLayer.Input.IsGameKeyDown(inputGameKeyId) ||
                screen.SceneLayer.Input.IsGameKeyPressed(inputGameKeyId))
            {
                status = "fixture_restore_rejected_input_held";
                return;
            }
            externalInputArmed = false;
        }
        if (!RestoreArrowAmmo(agent))
        {
            status = "fixture_restore_rejected_arrow_equipment";
            return;
        }
        if (!RestoreFork(agent))
        {
            status = "fixture_restore_rejected_fork_equipment";
            return;
        }
        if (previousMainHand != EquipmentIndex.None && !ReferenceEquals(agent.Equipment[previousMainHand].Item, previousMainHandItem))
        {
            status = "fixture_restore_rejected_equipment_changed";
            return;
        }
        if (agent.GetPrimaryWieldedItemIndex() != previousMainHand)
        {
            if (previousMainHand == EquipmentIndex.None)
                agent.TryToSheathWeaponInHand(Agent.HandIndex.MainHand, Agent.WeaponWieldActionType.InstantAfterPickUp);
            else
                agent.TryToWieldWeaponInSlot(previousMainHand, Agent.WeaponWieldActionType.InstantAfterPickUp, false);
            if (agent.GetPrimaryWieldedItemIndex() != previousMainHand)
            {
                status = "fixture_restore_rejected_wield_state";
                return;
            }
        }
        agent.TeleportToPosition(capturedPosition);
        agent.LookDirection = capturedLookDirection;
        ReleaseCamera();
        if (nativeCameraStaged)
        {
            screen.CameraBearing = capturedCameraBearing;
            screen.CameraElevation = capturedCameraElevation;
            nativeCameraStaged = false;
        }
        fixtureRestored = (agent.Position - capturedPosition).LengthSquared < 0.01f &&
            ReferenceEquals(screen.CustomCamera, capturedCamera) &&
            ((ownedForkItem == null && ownedAmmoItem == null) || agent.Equipment[EquipmentIndex.ExtraWeaponSlot].IsEmpty) &&
            agent.GetPrimaryWieldedItemIndex() == previousMainHand &&
            (previousMainHand == EquipmentIndex.None || ReferenceEquals(agent.Equipment[previousMainHand].Item, previousMainHandItem));
        status = fixtureRestored ? "fixture_restored" : "fixture_restore_mismatch";
        if (fixtureRestored) capturedAgent = null;
    }

    internal bool RestoreFork(Agent agent)
    {
        if (ownedForkItem == null && ownedAmmoItem == null) return true;
        if (!capturedExtraSlotEmpty) return false;
        var current = agent.Equipment[EquipmentIndex.ExtraWeaponSlot];
        if (current.IsEmpty) return true;
        if (!ReferenceEquals(current.Item, ownedForkItem) && !ReferenceEquals(current.Item, ownedAmmoItem)) return false;
        agent.DropItem(EquipmentIndex.ExtraWeaponSlot);
        return agent.Equipment[EquipmentIndex.ExtraWeaponSlot].IsEmpty;
    }

    private void ReleaseCamera()
    {
        if (stagingCamera == null) return;
        if (capturedScreen != null && ReferenceEquals(capturedScreen.CustomCamera, stagingCamera))
            capturedScreen.CustomCamera = capturedCamera;
        stagingCamera.ReleaseCamera();
        stagingCamera = null;
    }

    internal IEnumerable<UsableMachine> SelectObservedMachines(IEnumerable<UsableMachine> machines, int? requestedMachineId = null)
    {
        int? selectedId = requestedMachineId ?? observedMachineId;
        return machines.Where(machine => !selectedId.HasValue || machine.Id.Id == selectedId.Value);
    }

    internal static bool HasLooseAmmoPile(RangedSiegeWeapon weapon) => weapon is Mangonel || weapon is Trebuchet;

    internal static object DescribeAmmoSupply(RangedSiegeWeapon weapon, IEnumerable<UsableMachine> machines,
        INetworkAgentRegistry registry)
    {
        var piles = machines.OfType<SiegeMachineStonePile>().ToArray();
        var loader = weapon.LoadAmmoStandingPoint?.UserAgent ?? weapon.ReloaderAgent;
        CoopAgentInfo loaderInfo = null;
        if (loader != null) registry?.TryGetAgentInfo(loader, out loaderInfo);
        return new
        {
            weaponId = weapon.Id.Id,
            itemId = weapon.OriginalMissileItem?.StringId,
            // Null means unlimited ammo.
            remaining = weapon.StartingAmmoCount > 0 ? (int?)weapon.AmmoCount : null,
            loadedItemId = weapon.LoadedMissileItem?.StringId,
            hasLoader = loader != null,
            loaderId = loaderInfo?.AgentId.ToString("N"),
            // The live siege checks still read the pilot index from ammoSupply.
            pilotPointIndex = weapon.StandingPoints.IndexOf(weapon.PilotStandingPoint),
            loadPointId = weapon.LoadAmmoStandingPoint?.Id.Id,
            loadPointIndex = weapon.StandingPoints.IndexOf(weapon.LoadAmmoStandingPoint),
            pickupPoints = weapon.AmmoPickUpPoints.Where(point => weapon.StandingPoints.Contains(point)).Select(point =>
            {
                var owners = piles.Where(pile => pile.StandingPoints.Contains(point)).ToArray();
                return new
                {
                    pointId = point.Id.Id,
                    weaponPointIndex = weapon.StandingPoints.IndexOf(point),
                    machineId = owners.Length == 1 ? (int?)owners[0].Id.Id : null,
                    pointIndex = owners.Length == 1 ? owners[0].StandingPoints.IndexOf(point) : -1,
                    active = !point.IsDeactivated && !point.IsDisabledForPlayers,
                    vacant = !point.HasUser
                };
            }).ToArray()
        };
    }

    public object Observe(Guid? observedAgentId = null, int? requestedMachineId = null)
    {
        var screen = ScreenManager.TopScreen as MissionScreen;
        var agent = Mission?.MainAgent;
        var controller = Mission?.GetMissionBehavior<CoopBattleController>();
        var session = controller?.Session;
        var battleEndLogic = Mission?.GetMissionBehavior<BattleEndLogic>();
        ContainerProvider.TryResolve<INetworkAgentRegistry>(out var registry);
        CoopAgentInfo mainInfo = null;
        if (agent != null) registry?.TryGetAgentInfo(agent, out mainInfo);
        var selectedAgentId = observedAgentId ?? mainInfo?.AgentId;
        watchedAgentId = observedAgentId;
        return new
        {
            success = !removed && Mission == TaleWorlds.MountAndBlade.Mission.Current,
            sessionId = session?.InstanceId,
            controllerId = session?.OwnControllerId,
            hostControllerId = session?.HostControllerId,
            hostEpoch = session?.HostEpoch,
            mainAgentId = mainInfo?.AgentId.ToString("N"),
            observedAgent = selectedAgentId.HasValue ? ReadObservedAgent(selectedAgentId.Value, registry) : null,
            mainAgentPosition = DescribePosition(agent?.Position),
            screenPresent = screen != null,
            inputContextPresent = screen?.SceneLayer?.Input != null,
            mainAgentActive = agent?.IsActive() == true,
            wieldedSlot = agent == null ? -1 : (int)agent.GetPrimaryWieldedItemIndex(),
            focusedObject = Describe(interaction?.CurrentFocusedObject),
            focusedMachine = Describe(interaction?.CurrentFocusedMachine),
            nativeInteractable = interaction?._currentInteractableObject != null,
            focusEventObject = Describe(eventFocus),
            focusEventInteractable = eventInteractable,
            usingObject = agent?.IsUsingGameObject == true,
            usedObject = Describe(agent?.CurrentlyUsedGameObject),
            requestId, status, pressInvoked, externalInputArmed, inputVirtualKey, edgeObserved, edgeCleared, inputGameKeyId, tick,
            fixtureActive = capturedAgent != null,
            fixtureRestored, captureFailureReason,
            battleEndHoldReady = CanHoldBattleEnd(battleEndLogic, controller?.DebugEndConditionHoldReleased == true),
            battleEndHeld = capturedBattleEndLogic != null && ReferenceEquals(capturedBattleEndLogic, battleEndLogic) &&
                !capturedBattleEndLogic._canCheckForEndCondition,
            ownedForkItemId = ownedForkItem?.StringId,
            ownedAmmoItemId = ownedAmmoItem?.StringId,
            arrowPreparation = preparedArrowSlot == EquipmentIndex.None ? null : new
            {
                slot = (int)preparedArrowSlot, itemId = preparedArrowItem?.StringId,
                itemModifierId = preparedArrowModifier?.StringId,
                originalAmount = preparedArrowAmount, preparedAmount = preparedArrowAmount - 1
            },
            nativeCameraStaged, nativeAimTarget, observerFrame, functionalAction,
            rockThrow = ReadRockThrow(),
            stagingCameraActive = stagingCamera != null && ReferenceEquals(screen?.CustomCamera, stagingCamera),
            focusDiagnostic = ReadFocusDiagnostic(screen, agent),
            inputSamples = inputSamples.ToArray(),
            useDispatch = ReadUseDispatch(),
            receivedStates, localShots, receivedShots,
            equipment = ReadEquipment(agent),
            observedMachineId = requestedMachineId ?? observedMachineId,
            // Keep every input frame and the requested machine, even after focus is lost.
            machines = SelectObservedMachines(Mission?.MissionObjects.OfType<UsableMachine>() ?? Enumerable.Empty<UsableMachine>(), requestedMachineId)
                .Select(machine => new
            {
                id = machine.Id.Id,
                type = machine.GetType().Name,
                machine.IsDeactivated,
                machine.IsDisabled,
                gateState = machine is CastleGate gate ? (int?)gate.State : null,
                stoneAmmo = machine is StonePile stones ? (int?)stones.AmmoCount : null,
                stoneItemId = machine is StonePile pile ? pile.GivenItemID : null,
                hitPoints = machine.DestructionComponent?.HitPoint,
                ladderState = machine is SiegeLadder ladder ? (int?)ladder.State : null,
                ladderForkItemId = (machine as SiegeLadder)?._forkItem?.StringId,
                rangedState = machine is RangedSiegeWeapon weapon ? (int?)weapon.State : null,
                rangedStateName = (machine as RangedSiegeWeapon)?.State.ToString(),
                authority = controller?.DebugSiegeMachineState?.ObserveMachineAuthority(machine),
                manualReloadRequired = (machine as RangedSiegeWeapon)?.AttackClickWillReload,
                pilotPointIndex = machine is RangedSiegeWeapon ? (int?)machine.StandingPoints.IndexOf(machine.PilotStandingPoint) : null,
                ammoSupply = machine is RangedSiegeWeapon ranged && HasLooseAmmoPile(ranged)
                    ? DescribeAmmoSupply(ranged, Mission.MissionObjects.OfType<UsableMachine>(), registry)
                    : null,
                standingPoints = machine.StandingPoints.Select((point, index) =>
                {
                    try
                    {
                        float? distanceSquared = null;
                        float? heightDifference = null;
                        bool? reachable = null;
                        if (agent != null)
                        {
                            var userFrame = point.GetUserFrameForAgent(agent);
                            distanceSquared = userFrame.Origin.AsVec2.DistanceSquared(agent.Position.AsVec2);
                            float pointHeight = point.UseOwnPositionInsteadOfWorldPosition
                                ? point.GameEntity.GlobalPosition.z : userFrame.Origin.GetGroundVec3().z;
                            heightDifference = Math.Abs(pointHeight - agent.Position.z);
                            reachable = agent.CanReachAndUseObject(point, distanceSquared.Value);
                        }
                        return (object)new
                        {
                            index,
                            id = point.Id.Id,
                            point.IsDeactivated,
                            point.IsDisabledForPlayers,
                            disabledForMainAgent = agent == null ? (bool?)null : point.IsDisabledForAgent(agent),
                            occupied = point.UserAgent != null,
                            point.HasAIUser,
                            vacantForPlayer = !point.HasUser || point.HasAIUser,
                            ownedByMainAgent = agent != null && point.UserAgent == agent,
                            distanceSquared, heightDifference, reachable,
                            heightWithinReach = heightDifference.HasValue ? (bool?)(heightDifference.Value < 1.5f) : null,
                            x = point.GameEntity.GlobalPosition.X,
                            y = point.GameEntity.GlobalPosition.Y,
                            z = point.GameEntity.GlobalPosition.Z
                        };
                    }
                    catch (Exception exception)
                    {
                        return new { index, diagnosticError = exception.ToString() };
                    }
                }).ToArray()
            }).ToArray()
        };
    }

    internal object ReadObservedAgent(Guid agentId, INetworkAgentRegistry registry)
    {
        if (removed || Mission == null || !ReferenceEquals(Mission, TaleWorlds.MountAndBlade.Mission.Current) ||
            registry == null || !registry.TryGetAgentInfo(agentId, out var info) || info?.Agent == null ||
            info.AgentId != agentId || !ReferenceEquals(info.Agent.Mission, Mission) || !info.Agent.IsActive())
            return new { agentId = agentId.ToString("N"), available = false };

        var observed = info.Agent;
        return new
        {
            agentId = agentId.ToString("N"), available = true,
            originalOwner = info.OriginalOwner, currentAuthority = info.CurrentAuthority,
            tick, recordedUtc = DateTime.UtcNow.ToString("O"),
            usingObject = observed.IsUsingGameObject,
            usedObject = Describe(observed.CurrentlyUsedGameObject),
            equipment = ReadEquipment(observed),
            actions = Enumerable.Range(0, 2).Select(channel =>
            {
                int index = observed.GetCurrentAction(channel).Index;
                return new
                {
                    channel, index, name = AgentActionData.GetActionNameWithCode(index),
                    type = observed.GetCurrentActionType(channel).ToString()
                };
            }).ToArray()
        };
    }

    internal static object DescribePosition(Vec3? position)
    {
        if (!position.HasValue) return null;
        var value = position.Value;
        return new { x = value.x, y = value.y, z = value.z };
    }

    internal object ReadFocusDiagnostic(MissionScreen screen, Agent agent)
    {
        if (removed) return null;
        if (screen == null || agent == null)
            return new { tick, requestId, unavailable = "camera_agent_or_scene_missing" };
        object gates = null;
        try
        {
            var controller = Mission?.GetMissionBehavior<MissionMainAgentController>();
            var focusAgent = Agent.Main;
            gates = new
            {
                controllerPresent = controller != null,
                controllerDisabled = controller?.IsDisabled,
                controllerActivated = controller?._activated,
                agentState = agent == null ? (int?)null : (int)agent.State,
                agentAIControlled = agent?.IsAIControlled,
                sameFocusAgent = ReferenceEquals(agent, focusAgent),
                focusAgentPresent = focusAgent != null,
                ghostMode = screen?.IsCheatGhostMode,
                photoMode = screen?.IsPhotoModeEnabled,
                missionMode = Mission == null ? (int?)null : (int)Mission.Mode,
                itemInteractionEnabled = Mission?.IsMainAgentItemInteractionEnabled,
                objectInteractionEnabled = Mission?.IsMainAgentObjectInteractionEnabled,
                focusMountable = interaction?._currentInteractableObject is Agent mount && mount.IsMount,
                orderMenuOpen = Mission?.IsOrderMenuOpen,
                key25Down = screen?.SceneLayer?.Input?.IsGameKeyDown(25),
                ableToUseMachine = focusAgent?.IsAbleToUseMachine()
            };
            if (screen?.CombatCamera == null || focusAgent == null || Mission?.Scene == null)
                return new { tick, requestId, gates, unavailable = "camera_agent_or_scene_missing" };
            var camera = screen.CombatCamera;
            var position = camera.Position;
            var direction = camera.Direction;
            var agentPosition = focusAgent.Position;
            float horizontalDistance = new Vec2(position.X, position.Y)
                .Distance(new Vec2(agentPosition.X, agentPosition.Y));
            var origin = position + (direction * horizontalDistance);
            float length = 10f;
            bool blockerHit = Mission.Scene.FocusRayCastForFixedPhysics(origin, origin + (direction * length),
                out float blockerDistance, out Vec3 blockerPoint, out WeakGameEntity blocker,
                0.01f, unchecked((BodyFlags)(-251707585)));
            if (blockerHit) length = blockerDistance;
            bool terrainHit = Mission.Scene.RayCastForClosestEntityOrTerrain(origin, origin + (direction * length),
                out float terrainDistance, out Vec3 terrainPoint, out WeakGameEntity terrain,
                0.01f, unchecked((BodyFlags)(-251707585)));
            if (terrainHit && terrainDistance < length) length = terrainDistance;
            bool focusHit = Mission.Scene.FocusRayCastForFixedPhysics(origin, origin + (direction * (length + 0.1f)),
                out float focusDistance, out Vec3 focusPoint, out WeakGameEntity hit,
                0.2f, (BodyFlags)79617);
            object fallbackProbes = null;
            if (observedMachineId.HasValue)
            {
                bool nearHit = Mission.Scene.RayCastForClosestEntityOrTerrain(origin, origin + (direction * (length + 0.1f)),
                    out float nearDistance, out Vec3 nearPoint, out WeakGameEntity nearEntity, 0.2f, (BodyFlags)79617);
                bool wideHit = Mission.Scene.RayCastForClosestEntityOrTerrain(origin + (direction * 0.4f), origin + (direction * (length + 0.1f)),
                    out float wideDistance, out Vec3 widePoint, out WeakGameEntity wideEntity, 0.6f, (BodyFlags)79617);
                fallbackProbes = new
                {
                    length = length + 0.1f,
                    nearHit, nearDistance, nearPoint = DescribePosition(nearHit ? nearPoint : (Vec3?)null),
                    nearAncestors = DescribeAncestors(nearEntity),
                    wideHit, wideDistance, widePoint = DescribePosition(wideHit ? widePoint : (Vec3?)null),
                    wideAncestors = DescribeAncestors(wideEntity)
                };
            }
            return new
            {
                tick, requestId, gates,
                agentPosition = new[] { agentPosition.X, agentPosition.Y, agentPosition.Z },
                cameraPosition = new[] { position.X, position.Y, position.Z },
                cameraDirection = new[] { direction.X, direction.Y, direction.Z },
                stagingPosition = ReferenceEquals(stagingCamera, null) ? null
                    : new[] { stagingCamera.Position.X, stagingCamera.Position.Y, stagingCamera.Position.Z },
                stagingDirection = ReferenceEquals(stagingCamera, null) ? null
                    : new[] { stagingCamera.Direction.X, stagingCamera.Direction.Y, stagingCamera.Direction.Z },
                rayOrigin = new[] { origin.X, origin.Y, origin.Z },
                // These read-only probes do not replace vanilla's agent and wider fallback ray selection.
                fallbackProbes,
                rayProbe = new
                {
                    length, blockerHit, blockerDistance,
                    blockerPoint = DescribePosition(blockerHit ? blockerPoint : (Vec3?)null),
                    blockerAncestors = DescribeAncestors(blocker),
                    terrainHit, terrainDistance, terrainPoint = DescribePosition(terrainHit ? terrainPoint : (Vec3?)null),
                    terrainAncestors = DescribeAncestors(terrain),
                    focusHit, focusDistance, focusPoint = DescribePosition(focusHit ? focusPoint : (Vec3?)null),
                    focusAncestors = DescribeAncestors(hit)
                }
            };
        }
        catch (Exception exception)
        {
            return new { tick, requestId, gates, diagnosticError = exception.ToString() };
        }
    }

    private static object[] DescribeAncestors(WeakGameEntity entity)
    {
        var ancestors = new List<object>();
        for (int depth = 0; entity.IsValid && depth < 16; depth++, entity = entity.Parent)
        {
            var focus = entity.GetFirstScriptWithInterfaceOfType<IFocusable>();
            var missionObject = entity.GetFirstScriptOfType<MissionObject>();
            var ancestor = new
            {
                depth, entityPointer = entity.Pointer.ToUInt64().ToString("X16"),
                id = missionObject?.Id.Id, type = missionObject?.GetType().Name,
                focus = Describe(focus), isFocusable = focus?.IsFocusable
            };
            ancestors.Add(depth == 0 ? new
            {
                ancestor.depth, ancestor.entityPointer, name = entity.Name, bodyFlags = (int)entity.BodyFlag,
                min = DescribePosition(entity.GlobalBoxMin), max = DescribePosition(entity.GlobalBoxMax),
                ancestor.id, ancestor.type, ancestor.focus, ancestor.isFocusable
            } : (object)ancestor);
        }
        return ancestors.ToArray();
    }

    private static object[] ReadEquipment(Agent agent)
    {
        if (agent == null) return Array.Empty<object>();
        var slots = new List<object>();
        for (EquipmentIndex index = EquipmentIndex.WeaponItemBeginSlot;
             index < EquipmentIndex.NumAllWeaponSlots; index++)
        {
            var weapon = agent.Equipment[index];
            slots.Add(new
            {
                slot = (int)index, itemId = weapon.Item?.StringId, amount = weapon.Amount,
                itemModifierId = weapon.ItemModifier?.StringId,
                modifiedMaxAmount = weapon.ModifiedMaxAmount,
                weaponClass = weapon.Item?.PrimaryWeapon?.WeaponClass.ToString()
            });
        }
        return slots.ToArray();
    }

    private static object Describe(IFocusable focus)
    {
        if (focus == null) return null;
        var missionObject = focus as MissionObject;
        return new { type = focus.GetType().Name, id = missionObject?.Id.Id };
    }
}
#endif
