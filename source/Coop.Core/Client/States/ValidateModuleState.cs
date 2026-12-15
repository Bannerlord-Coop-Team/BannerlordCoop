using Common;
using Common.Logging;
using Common.Messaging;
using Common.Network;
using Coop.Core.Common;
#if DEBUG
using Coop.Core.Common.Commands;
#endif
using Coop.Core.Server.Connections.Messages;
using GameInterface.Localization;
using GameInterface.Services.CharacterCreation.Messages;
using GameInterface.Services.Entity;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.GameState.Interfaces;
using GameInterface.Services.Modules;
using GameInterface.Services.Modules.Validators;
using Serilog;
using System;
using System.Threading;
using TaleWorlds.Localization;

namespace Coop.Core.Client.States;

/// <summary>
/// State Logic Controller for the Validate Module Client State
/// </summary>
public class ValidateModuleState : ClientStateBase
{
    private static readonly ILogger Logger = LogManager.GetLogger<ValidateModuleState>();

    /// <summary>
    /// How long the client waits for the server's validation responses before giving up. The
    /// exchange is two immediate request/response roundtrips, so anything beyond this means the
    /// server never answered (validation crashed server-side, or the builds are so different the
    /// request could not even be deserialized) — without a deadline the player would sit on the
    /// "Validating modules..." loading screen forever.
    /// </summary>
    internal static readonly TimeSpan ValidationTimeout = TimeSpan.FromSeconds(30);

    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IControllerIdProvider controllerIdProvider;
    private readonly ICoopFinalizer coopFinalizer;
    private readonly IGameStateInterface gameStateInterface;
    private readonly IModuleInfoProvider moduleInfoProvider;
    private readonly IModuleValidator moduleValidator;
    private readonly Timer validationTimeoutTimer;

    private volatile bool disposed;

    // The validation exchange has exactly one outcome: the server's terminal response transitions the
    // state forward (LoadSavedData / character creation), or a failure/timeout/disconnect tears coop
    // down. Both race across the poller thread (validation responses) and the game thread (the timeout
    // timer), so every terminal path claims this latch via Interlocked before touching Logic — the
    // first caller wins and runs, all others no-op. That keeps the timeout from destroying the
    // container under an in-flight forward transition (between Handle_NetworkClientValidated starting
    // and reaching LoadSavedData) and runs teardown exactly once. Dispose claims it too, so a timeout
    // firing as the state cleanly transitions finds completion handled instead of tearing the next
    // state down.
    private int completionClaimed;
    private TextObject disconnectReason;

    // Claims this state's single completion for the calling terminal path; returns false if another
    // terminal path (forward transition, teardown, or Dispose) already claimed it.
    private bool TryClaimCompletion() => Interlocked.Exchange(ref completionClaimed, 1) == 0;

    public ValidateModuleState(
        IClientLogic logic,
        IMessageBroker messageBroker,
        INetwork network,
        IControllerIdProvider controllerIdProvider,
        ICoopFinalizer coopFinalizer,
        IGameStateInterface gameStateInterface,
        IModuleInfoProvider moduleInfoProvider,
        IModuleNameProvider moduleNameProvider,
        IModuleValidator moduleValidator) : base(logic)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.controllerIdProvider = controllerIdProvider;
        this.coopFinalizer = coopFinalizer;
        this.gameStateInterface = gameStateInterface;
        this.moduleInfoProvider = moduleInfoProvider;
        this.moduleValidator = moduleValidator;
        messageBroker.Subscribe<NetworkModuleVersionsValidated>(Handle_NetworkModuleVersionsValidated);
        messageBroker.Subscribe<NetworkClientValidated>(Handle_NetworkClientValidated);

#if DEBUG
        controllerIdProvider.SetControllerFromProgramArgs();
#else
        controllerIdProvider.SetControllerAsPlatformId();
#endif

#if DEBUG
        network.SendAll(new NetworkModuleVersionsValidate(
            moduleInfoProvider.GetModuleInfos(), JoinBuildDebugCommands.ReportedBuildVersion, moduleNameProvider.GetDisplayName));
#else
        network.SendAll(new NetworkModuleVersionsValidate(
            moduleInfoProvider.GetModuleInfos(), ModInformation.BuildVersion, moduleNameProvider.GetDisplayName));
#endif

        // One-shot deadline covering this state's whole exchange; leaving the state disposes it.
        // The timer thread only marshals — the decision runs on the game thread like every other
        // state transition. RunSafe (not Run) so a throw during teardown is logged instead of
        // escaping into the game-loop pump and killing that frame's queue drain.
        validationTimeoutTimer = new Timer(
            _ => GameThread.RunSafe(TimeoutValidation), null, ValidationTimeout, Timeout.InfiniteTimeSpan);
    }

    public override void Dispose()
    {
        disposed = true;
        // Claim completion so an in-flight timeout callback that already passed its guard finds it
        // handled and no-ops (see TimeoutValidation / Disconnect).
        Interlocked.Exchange(ref completionClaimed, 1);
        validationTimeoutTimer?.Dispose();
        messageBroker.Unsubscribe<NetworkModuleVersionsValidated>(Handle_NetworkModuleVersionsValidated);
        messageBroker.Unsubscribe<NetworkClientValidated>(Handle_NetworkClientValidated);
    }

    internal void TimeoutValidation()
    {
        // Marshaled onto the game thread by the timer callback. The guard cheaply skips the common
        // case where the state was already left; claiming completion below — before logging or tearing
        // down — is what actually closes the race with a validation response landing at the same
        // instant. If that response (running on the poller thread) already claimed completion, this
        // no-ops entirely: no spurious teardown of the container it is mid-transition into, no
        // spurious error log.
        if (disposed || Logic.State != this) return;
        if (!TryClaimCompletion()) return;

        Logger.Error(
            "Timed out after {Timeout}s waiting for the server to validate the connection",
            ValidationTimeout.TotalSeconds);

        disconnectReason = new TextObject("{=str_coop_connection_validation_timed_out}Timed out waiting for the server to validate the connection.\n" +
            "The server may be running an incompatible version of the mod.");
        TearDown();
    }

    internal void Handle_NetworkModuleVersionsValidated(MessagePayload<NetworkModuleVersionsValidated> obj)
    {
        if (!ModInformation.MatchesBuildVersion(obj.What.CoopBuildVersion))
        {
            RejectModuleValidation(GetIncompatibleBuildReason(obj.What.CoopBuildVersion));
            return;
        }

        // Reaching this handshake proves both sides run Coop; only a version mismatch should block it.
        bool accepted = obj.What.Matches ||
            string.Equals(obj.What.Reason, NetworkModuleVersionsValidated.UnsupportedCoopModuleReason, StringComparison.Ordinal);
        if (!accepted)
        {
            RejectModuleValidation(LiteralText.From(obj.What.Reason));
            return;
        }

        // The server can only see that this client enabled a DLC it accepts, not whether this client can run it.
        if (!moduleValidator.ValidateNoDlc(moduleInfoProvider.GetModuleInfos(), out _))
        {
            var unsupportedDlc = new TextObject("{=str_coop_connection_server_needs_unsupported_dlc}The server needs a DLC this co-op build can't run. " +
                "The co-op log has the details.");
            RejectModuleValidation(unsupportedDlc);
            return;
        }

        network.SendAll(new NetworkClientValidate(controllerIdProvider.ControllerId));
    }

    private static TextObject GetIncompatibleBuildReason(string? serverBuildVersion)
    {
        if (string.IsNullOrEmpty(serverBuildVersion))
        {
            return new TextObject("{=str_coop_connection_incompatible_build_unknown_server}Incompatible co-op mod build. " +
                    "This client uses '{CLIENT_BUILD}', but the server did not report an exact build. " +
                    "Update the co-op mod on both sides.")
                .SetTextVariable("CLIENT_BUILD", LiteralText.From(ModInformation.BuildVersion));
        }

        return new TextObject("{=str_coop_connection_incompatible_build}Incompatible co-op mod build. " +
                "This client uses '{CLIENT_BUILD}', but the server uses '{SERVER_BUILD}'. " +
                "Update the co-op mod on both sides.")
            .SetTextVariable("CLIENT_BUILD", LiteralText.From(ModInformation.BuildVersion))
            .SetTextVariable("SERVER_BUILD", LiteralText.From(serverBuildVersion));
    }

    private void RejectModuleValidation(TextObject reason)
    {
        // Not rendered here: this runs on the poller, and the message handler renders it on the game thread.
        TextObject message = new TextObject("{=str_coop_connection_module_validation_failed}Module validation failed!\n" +
                "Reason: {REASON}")
            .SetTextVariable("REASON", reason);
        messageBroker.Publish(this, new ShowLocalizedInformation(message));

        // Carry the reason into the teardown pop-up: the information message above lands in the
        // chat log, which is invisible behind the forced loading screen the player is watching.
        disconnectReason = message;
        Logic.Disconnect();
    }

    internal void Handle_NetworkClientValidated(MessagePayload<NetworkClientValidated> obj)
    {
        if (obj.What.HeroExists)
        {
            // Claim before touching Logic so a concurrent timeout cannot tear down the container
            // while this handler resolves and enters the next state.
            if (!TryClaimCompletion()) return;

            Logic.Player = obj.What.Player;
            Logic.LoadSavedData();
        }
        else
        {
            // Leave validation before vanilla activates the intro video, otherwise its forced loading
            // window stays over the video until the real character-creation state activates.
            GameThread.RunSafe(BeginCharacterCreation, context: nameof(Handle_NetworkClientValidated));
        }
    }

    private void BeginCharacterCreation()
    {
        if (disposed || Logic.State != this) return;
        if (!TryClaimCompletion()) return;

        try
        {
            Logic.SetState<CharacterCreationState>();
            gameStateInterface.StartNewGame();
        }
        catch (Exception e)
        {
            Logger.Error(e, "Failed to start character creation");
            var creationFailed = new TextObject("{=str_coop_connection_character_creation_failed}Failed to start character creation.");
            coopFinalizer.Finalize(creationFailed);
        }
    }

    public override void EnterMainMenu()
    {
    }

    public override void LoadSavedData()
    {
        Logic.SetState<ReceivingSavedDataState>();
    }

    public override void Connect()
    {
    }

    public override void Disconnect()
    {
        // Teardown can be initiated from the game thread (validation-timeout timer) and the poller
        // thread (a denied or late validation response) at the same instant, and it is mutually
        // exclusive with a successful forward transition; the shared completion latch runs
        // CoopFinalizer exactly once.
        if (!TryClaimCompletion()) return;

        TearDown();
    }

    private void TearDown()
    {
        validationTimeoutTimer?.Dispose();

        // Finalize tears down coop (EndCoopMode -> DestroyContainer), which disposes the container the
        // state machine resolves from — so do NOT SetState afterwards (it would resolve from a disposed
        // container and throw). This matches the teardown in the other states (e.g. CampaignState).
        coopFinalizer.Finalize(disconnectReason ?? ConnectionTexts.ClientStoppedReason);
    }

    public override void EnterCampaignState()
    {
    }

    public override void EnterMissionState()
    {
    }

    public override void ExitGame()
    {
    }

    public override void StartCharacterCreation()
    {
        messageBroker.Publish(this, new StartCharacterCreation());
    }

    public override void ValidateModules()
    {
    }
}
