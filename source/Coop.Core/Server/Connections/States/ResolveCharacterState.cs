using Common;
using Common.Logging;
using Common.Messaging;
using Common.Network;
using Common.Network.Messages;
using Coop.Core.Client.Services.Heroes.Messages;
using Coop.Core.Server.Connections.Messages;
using Coop.Core.Server.Services.Players.Messages;
using GameInterface.Services.Kingdoms;
using GameInterface.Services.Modules;
using GameInterface.Services.Modules.Validators;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using LiteNetLib;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Library;

namespace Coop.Core.Server.Connections.States;

/// <summary>
/// State representing a connection determining if a character already
/// exists for this connection
/// </summary>
public class ResolveCharacterState : ConnectionStateBase
{
    private static readonly ILogger Logger = LogManager.GetLogger<ResolveCharacterState>();

    // How the game thread step left a rejoining player's registration
    private enum RejoinRepair
    {
        RegistrationChanged,
        HeroMissing,
        NotRecoverable,
        Ready,
    }

    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IModuleValidator moduleValidator;
    private readonly IPlayerManager playerManager;
    private readonly IPlayerPartyRestorer playerPartyRestorer;
    private readonly IObjectManager objectManager;
    private readonly IModuleInfoProvider moduleInfoProvider;
    private readonly IModuleNameProvider moduleNameProvider;
    private readonly IExistingPlayerSender existingPlayerSender;
    private readonly ISteamBanList steamBanList;
    private readonly IJoinValidationDenialLog denialLog;
    private readonly INetworkConfig networkConfig;

    // Refused validations on this connection; only the first is logged.
    private int denials;

    public ResolveCharacterState(IConnectionLogic connectionLogic,
        IMessageBroker messageBroker,
        INetwork network,
        IModuleValidator moduleValidator,
        IPlayerManager playerManager,
        IPlayerPartyRestorer playerPartyRestorer,
        IObjectManager objectManager,
        IModuleInfoProvider moduleInfoProvider,
        IModuleNameProvider moduleNameProvider,
        IExistingPlayerSender existingPlayerSender,
        ISteamBanList steamBanList,
        IJoinValidationDenialLog denialLog,
        INetworkConfig networkConfig)
        : base(connectionLogic)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.moduleValidator = moduleValidator;
        this.playerManager = playerManager;
        this.playerPartyRestorer = playerPartyRestorer;
        this.objectManager = objectManager;
        this.moduleInfoProvider = moduleInfoProvider;
        this.moduleNameProvider = moduleNameProvider;
        this.existingPlayerSender = existingPlayerSender;
        this.steamBanList = steamBanList;
        this.denialLog = denialLog;
        this.networkConfig = networkConfig;

        messageBroker.Subscribe<NetworkClientValidate>(Handle_ClientValidate);
        messageBroker.Subscribe<NetworkModuleVersionsValidate>(Handle_ModuleVersionsValidate);
    }

    public override void Dispose()
    {
        messageBroker.Unsubscribe<NetworkClientValidate>(Handle_ClientValidate);
        messageBroker.Unsubscribe<NetworkModuleVersionsValidate>(Handle_ModuleVersionsValidate);

        int total = Volatile.Read(ref denials);
        if (total > 1)
            LogDenial(() => denialLog.ReportRepeats(ConnectionLogic.Peer, total));
    }

    internal void Handle_ModuleVersionsValidate(MessagePayload<NetworkModuleVersionsValidate> obj)
    {
        // Same guard as Handle_ClientValidate: every connection in this state receives every
        // client's broadcastable messages, so without it each concurrent joiner would also be
        // answered with a result computed from another client's module list.
        var peer = obj.Who as NetPeer;
        if (peer != ConnectionLogic.Peer) return;

        bool result;
        string error;
        JoinDenialKind? denial = null;
        try
        {
            var clientModules = obj.What.Modules;
            var serverModules = moduleInfoProvider.GetModuleInfos();

            if (!ModInformation.MatchesBuildVersion(obj.What.CoopBuildVersion))
            {
                result = false;
                error = GetIncompatibleBuildReason(obj.What.CoopBuildVersion);
                denial = JoinDenialKind.BuildMismatch;
            }
            else
            {
                result = moduleValidator.Validate(
                    serverModules,
                    clientModules.Select(ConvertToModuleInfo),
                    out error,
                    DisplayNames(clientModules, serverModules));

                // Decisions are addressed by list index, so a player who can't rebuild a synced decision type
                // (or proposes one the server can't) would shift every later vote. This also replaces the lone Coop
                // reason, which the client would otherwise join on.
                if (!KingdomDecisionTypeRegistry.Matches(obj.What.KingdomDecisionTypes, out string decisionTypeError))
                {
                    error = (result || string.Equals(error, NetworkModuleVersionsValidated.UnsupportedCoopModuleReason, StringComparison.Ordinal))
                        ? decisionTypeError
                        : error + Environment.NewLine + decisionTypeError;
                    result = false;
                }

                // The client joins anyway on the lone Coop reason, so only log real refusals.
                if (!result && !string.Equals(error, NetworkModuleVersionsValidated.UnsupportedCoopModuleReason, StringComparison.Ordinal))
                    denial = JoinDenialKind.ModuleValidation;
            }
        }
        catch (Exception e)
        {
            // A throw here used to die in the network poller, so the client never received an
            // answer and sat on the "Validating modules..." loading screen forever. Answer with a
            // denial instead so the joiner gets a visible reason.
            Logger.Error(e, "Module validation threw for peer {Peer}", ConnectionLogic.Peer?.Id);
            result = false;
            error = $"The server failed to validate the module list ({e.GetType().Name}). " +
                    "Check that the client and server run the same game and mod versions.";
        }

        var validateMessage = new NetworkModuleVersionsValidated(
            result,
            error,
            ModInformation.BuildVersion);
        network.SendImmediate(ConnectionLogic.Peer, validateMessage);

        if (denial.HasValue && Interlocked.Increment(ref denials) == 1)
            LogDenial(() => denialLog.Report(ConnectionLogic.Peer, denial.Value, obj.What.CoopBuildVersion, error));
    }

    private void LogDenial(Action log)
    {
        // Only a log line, so a failure must not escape into the network poller or a state change.
        try
        {
            log();
        }
        catch (Exception e)
        {
            Logger.Error(e, "Logging the join validation denial for peer {Peer} failed", ConnectionLogic.Peer?.Id);
        }
    }

    private static string GetIncompatibleBuildReason(string? clientBuildVersion)
    {
        if (string.IsNullOrEmpty(clientBuildVersion))
        {
            return $"Incompatible co-op mod build. The server uses '{ModInformation.BuildVersion}', " +
                   "but the client did not report an exact build. Update the co-op mod on both sides.";
        }

        return $"Incompatible co-op mod build. The server uses '{ModInformation.BuildVersion}', " +
               $"but the client uses '{clientBuildVersion}'. Update the co-op mod on both sides.";
    }

    internal void Handle_ClientValidate(MessagePayload<NetworkClientValidate> obj)
    {
        var peer = obj.Who as NetPeer;
        if (peer != ConnectionLogic.Peer) return;

        try
        {
            if (steamBanList.IsBanned(obj.What.PlayerId))
            {
                Logger.Warning(
                    "Controller {ControllerId} is banned; disconnecting the joining peer",
                    obj.What.PlayerId);
                peer.Disconnect();
                return;
            }

            ResolveCharacter(peer, obj.What.PlayerId);
        }
        catch (Exception e)
        {
            // Same reasoning as Handle_ModuleVersionsValidate: a throw here dies in the network
            // poller with no answer sent, so the joiner sits on the loading screen until its
            // validation deadline expires. NetworkClientValidated carries no reason, and
            // answering "no hero" would push the player into creating a second character, so
            // drop the connection instead — the client surfaces a disconnect immediately.
            Logger.Error(e, "Resolving the character for peer {Peer} failed; disconnecting the joiner", peer?.Id);

            // Nothing may escape into the poller, including the teardown itself.
            try
            {
                peer?.Disconnect();
            }
            catch (Exception disconnectFailure)
            {
                Logger.Error(disconnectFailure, "Disconnecting peer {Peer} failed", peer?.Id);
            }
        }
    }

    private void ResolveCharacter(NetPeer peer, string controllerId)
    {
        if (!playerManager.TryGetPlayer(controllerId, out var player))
        {
            RouteToCharacterCreation(peer);
            return;
        }

        if (!TryTakeOverPreviousConnection(peer, controllerId, player)) return;

        var outcome = RunRepairOnGameThread(peer, player);

        switch (outcome.Repair)
        {
            case RejoinRepair.RegistrationChanged:
                Logger.Warning(
                    "The registration for hero {HeroId} changed before peer {Peer} rejoined it; disconnecting the joiner",
                    outcome.Registration.HeroId, peer.Id);
                peer.Disconnect();
                return;

            case RejoinRepair.NotRecoverable:
                Logger.Error(
                    "Controller {ControllerId} hero {HeroId} has no recoverable player party; disconnecting the joiner",
                    controllerId,
                    player.HeroId);
                peer.Disconnect();
                return;

            case RejoinRepair.HeroMissing:
                // Registered, but the hero it names is not in the campaign. RepairOnGameThread already removed
                // the stale registration atomically before returning here, so character creation can register cleanly.
                Logger.Warning(
                    "Controller {ControllerId} is registered to hero {HeroId}, which no longer exists; " +
                    "dropping the stale registration and creating a new character",
                    controllerId, player.HeroId);
                RouteToCharacterCreation(peer);
                return;

            case RejoinRepair.Ready:
                if (peer.ConnectionState != ConnectionState.Connected)
                {
                    Logger.Warning(
                        "Peer {Peer} disconnected while repairing hero {HeroId}; skipping bind",
                        peer.Id, outcome.Registration.HeroId);
                    peer.Disconnect();
                    ScheduleOfflineParking(outcome.Registration, $"peer {peer.Id} disconnected before binding");
                    return;
                }

                // Bind only after the blocking game-thread wait returned, never from a late repair whose waiter already
                // timed out and disconnected this peer. TrySetPeer rechecks IsCurrentRegistration under registrySync.
                if (!playerManager.TrySetPeer(outcome.Registration, peer))
                {
                    Logger.Warning(
                        "The registration for hero {HeroId} changed before peer {Peer} rejoined it; disconnecting the joiner",
                        outcome.Registration.HeroId, peer.Id);
                    peer.Disconnect();
                    return;
                }

                network.SendImmediate(peer, new NetworkClientValidated(true, outcome.Registration));
                ConnectionLogic.TransferSave(outcome.Registration);

                existingPlayerSender.SendExistingPlayers(peer, controllerId);
                return;
        }
    }

    private void RouteToCharacterCreation(NetPeer peer)
    {
        network.SendImmediate(peer, new NetworkClientValidated(false, null));
        ConnectionLogic.CreateCharacter();
    }

    // Resolve campaign objects and repair the registration on the game thread.
    // A loaded party can be registered by an earlier queued apply even though this poll-thread
    // validation has already arrived.
    private RejoinOutcome RunRepairOnGameThread(NetPeer peer, Player player)
    {
        const int Waiting = 0;
        const int RepairCompleted = 1;
        const int RepairFailed = 2;
        const int WaiterLeft = 3;

        RejoinOutcome outcome = null;
        Exception failure = null;
        int state = Waiting;
        try
        {
            GameThread.Run(() =>
            {
                // Catch inside the queued action so a throwing repair cannot cancel other actions dequeued in the same batch.
                try
                {
                    var result = RepairOnGameThread(peer, player);
                    outcome = result;
                    if (Interlocked.CompareExchange(ref state, RepairCompleted, Waiting) != Waiting &&
                        result.Repair == RejoinRepair.Ready)
                    {
                        // Waiter already timed out and left: keep the repaired registration, and apply offline parking
                        // right here on the game thread so a newly created recovery party does not stay active unowned.
                        RequestOfflineParkingOnGameThread(
                            result.Registration,
                            $"peer {peer.Id} stopped waiting during rejoin repair");
                    }
                }
                catch (Exception ex)
                {
                    failure = ex;
                    if (Interlocked.CompareExchange(ref state, RepairFailed, Waiting) != Waiting)
                    {
                        Logger.Error(ex, "Late rejoin repair for hero {HeroId} failed after peer {Peer} stopped waiting",
                            player.HeroId, peer.Id);
                    }
                }
            }, blocking: true);
        }
        catch
        {
            int previous = Interlocked.Exchange(ref state, WaiterLeft);
            if (previous == RepairFailed)
            {
                Logger.Error(failure, "Late rejoin repair for hero {HeroId} failed after peer {Peer} stopped waiting",
                    player.HeroId, peer.Id);
            }
            else if (previous == RepairCompleted && outcome.Repair == RejoinRepair.Ready)
            {
                ScheduleOfflineParking(
                    outcome.Registration,
                    $"peer {peer.Id} stopped waiting during rejoin repair");
            }
            throw;
        }

        if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
        return outcome;
    }

    private void RequestOfflineParkingOnGameThread(Player registration, string reason)
    {
        messageBroker.Publish(this, new OfflinePlayerPartyParkingRequested(registration, reason));
    }

    private void ScheduleOfflineParking(Player registration, string reason)
    {
        GameThread.RunSafe(
            () => RequestOfflineParkingOnGameThread(registration, reason),
            context: nameof(ResolveCharacterState));
    }

    // Checks the registration and repairs its party in one game thread step.
    private RejoinOutcome RepairOnGameThread(NetPeer peer, Player player)
    {
        // A retirement with an heir or a deletion queued ahead of this step can replace the registration the caller
        // read, and restoring its retired hero would build a party nobody plays
        if (!playerManager.IsCurrentRegistration(player)) return new RejoinOutcome(RejoinRepair.RegistrationChanged, player);

        if (!objectManager.TryGetObjectWithLogging(player.HeroId, out Hero _))
        {
            return playerManager.RemovePlayer(player)
                ? new RejoinOutcome(RejoinRepair.HeroMissing, player)
                : new RejoinOutcome(RejoinRepair.RegistrationChanged, player);
        }

        if (!playerPartyRestorer.TryRestore(player, out var restoredPlayer)) return new RejoinOutcome(RejoinRepair.NotRecoverable, player);
        if (!ReferenceEquals(restoredPlayer, player))
        {
            if (!playerManager.ReplacePlayer(player, restoredPlayer)) return new RejoinOutcome(RejoinRepair.NotRecoverable, player);

            // Sent in the same game thread step as the swap, so a later heir swap or deletion reaches clients after it
            network.SendAllBut(peer, new NetworkPlayerRegistrationUpdated(restoredPlayer));
        }

        return new RejoinOutcome(RejoinRepair.Ready, restoredPlayer);
    }

    private sealed class RejoinOutcome
    {
        public RejoinOutcome(RejoinRepair repair, Player registration)
        {
            Repair = repair;
            Registration = registration;
        }

        public RejoinRepair Repair { get; }
        public Player Registration { get; }
    }

    // One connection per player. A quiet old connection is this player back from a crash, so drop its mapping,
    // park its party while the replacement loads, and disconnect it; one still talking keeps playing instead.
    private bool TryTakeOverPreviousConnection(NetPeer peer, string controllerId, Player player)
    {
        if (!playerManager.TryGetPeer(controllerId, out var previousPeer)) return true;
        if (ReferenceEquals(previousPeer, peer)) return true;
        if (previousPeer.ConnectionState != ConnectionState.Connected)
        {
            DropSupersededPeer(player, previousPeer, $"peer {previousPeer.Id} was already closing on rejoin");
            return true;
        }

        if (previousPeer.TimeSinceLastPacket < networkConfig.RejoinSilenceTimeout.TotalMilliseconds)
        {
            Logger.Warning(
                "Hero {HeroId} is still played from peer {PreviousPeer}; refusing the second connection from peer {Peer}",
                player.HeroId, previousPeer.Id, peer.Id);
            peer.Disconnect();
            return false;
        }

        Logger.Warning(
            "Hero {HeroId} rejoined from peer {Peer}; dropping its silent old connection, peer {PreviousPeer}",
            player.HeroId, peer.Id, previousPeer.Id);
        // Drop the old peer's mapping immediately so no queued or same-batch packet from it can authorize after takeover.
        DropSupersededPeer(player, previousPeer, $"peer {previousPeer.Id} was replaced on rejoin");
        previousPeer.Disconnect();
        return true;
    }

    private void DropSupersededPeer(Player player, NetPeer previousPeer, string reason)
    {
        playerManager.ClearPeer(previousPeer);
        messageBroker.Publish(this, new PlayerConnectionStateChanged());
        ScheduleOfflineParking(player, reason);
    }

    public override void CreateCharacter()
    {
        ConnectionLogic.SetState<CreateCharacterState>();
    }

    public override void TransferSave(Player acknowledgedPlayer)
    {
        // SetTransferSaveState packages and sends the save synchronously; then move to LoadingState to await the
        // client reporting it has entered the campaign. Load() must run here (not inside the
        // TransferSaveState ctor) so it resolves against TransferSaveState, not this state.
        ConnectionLogic.SetTransferSaveState(acknowledgedPlayer);
        ConnectionLogic.Load();
    }

    public override void Load()
    {
    }

    public override void EnterCampaign()
    {
    }

    public override void EnterMission()
    {
    }

    // Names only make the refusal readable: the client's for its modules (older clients send none),
    // the server's own for modules the client lacks.
    private Dictionary<string, string> DisplayNames(IEnumerable<NetworkModuleInfo> clientModules, IEnumerable<ModuleInfo> serverModules)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var module in clientModules)
        {
            if (module?.Id != null && !string.IsNullOrWhiteSpace(module.Name))
                names[module.Id] = module.Name;
        }

        foreach (var module in serverModules)
        {
            if (module.Id == null || names.ContainsKey(module.Id)) continue;

            var name = moduleNameProvider.GetDisplayName(module.Id);
            if (!string.IsNullOrWhiteSpace(name))
                names[module.Id] = name;
        }

        return names;
    }

    private static ModuleInfo ConvertToModuleInfo(NetworkModuleInfo networkModuleInfo)
    {
        return new ModuleInfo()
        {
            Id = networkModuleInfo.Id,
            IsOfficial = networkModuleInfo.IsOfficial,
            IsDlc = networkModuleInfo.IsDlc,
            Version = new ApplicationVersion((ApplicationVersionType)networkModuleInfo.Version.ApplicationVersionType, networkModuleInfo.Version.Major, networkModuleInfo.Version.Minor, networkModuleInfo.Version.Revision, networkModuleInfo.Version.ChangeSet)
        };
    }
}
