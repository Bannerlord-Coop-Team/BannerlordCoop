using Common;
using Common.Logging;
using Common.Messaging;
using Common.Network;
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
        PeerDisconnected,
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
        IJoinValidationDenialLog denialLog)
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
        if (playerManager.TryGetPlayer(controllerId, out var player))
        {
            var (repair, registration) = RunRepairOnGameThread(peer, player);
            switch (repair)
            {
                case RejoinRepair.RegistrationChanged:
                    Logger.Warning(
                        "The registration for hero {HeroId} changed before peer {Peer} rejoined it; disconnecting the joiner",
                        registration.HeroId, peer.Id);
                    peer.Disconnect();
                    return;

                case RejoinRepair.PeerDisconnected:
                    Logger.Warning(
                        "Peer {Peer} disconnected during rejoin repair for hero {HeroId}; disconnecting the joiner",
                        peer.Id, registration.HeroId);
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
                    // Falls through to character creation.
                    break;

                case RejoinRepair.Ready:
                    network.SendImmediate(peer, new NetworkClientValidated(true, registration));
                    ConnectionLogic.TransferSave(registration);

                    existingPlayerSender.SendExistingPlayers(peer, controllerId);
                    return;
            }
        }

        network.SendImmediate(peer, new NetworkClientValidated(false, null));
        ConnectionLogic.CreateCharacter();
    }

    // Resolve campaign objects, repair the registration, and bind the peer in one game-thread step.
    // A loaded party can be registered by an earlier queued apply even though this poll-thread validation arrived.
    private (RejoinRepair Repair, Player Registration) RunRepairOnGameThread(NetPeer peer, Player player)
    {
        Exception failure = null;
        (RejoinRepair Repair, Player Registration) outcome = default;
        var waitAbandoned = false;

        try
        {
            GameThread.Run(() =>
            {
                // Catch inside the queued action so a throwing repair cannot cancel other actions dequeued in the same batch.
                try
                {
                    outcome = RepairOnGameThread(peer, player, () => Volatile.Read(ref waitAbandoned));
                }
                catch (Exception ex)
                {
                    failure = ex;
                    // Log here only when the poll thread already stopped waiting; otherwise Handle_ClientValidate logs once.
                    if (Volatile.Read(ref waitAbandoned))
                        Logger.Error(ex, "Rejoin repair for hero {HeroId} failed after peer {Peer} stopped waiting", player.HeroId, peer.Id);
                }
            }, blocking: true);
        }
        catch
        {
            Volatile.Write(ref waitAbandoned, true);
            // The game-thread queue is ordered, so a follow-up park runs after any late repair and parks the
            // controller's current registration if no current peer is connected.
            GameThread.RunSafe(
                () => PublishOfflineParking(player.ControllerId, $"peer {peer.Id} stopped waiting during rejoin repair"),
                context: nameof(ResolveCharacterState));
            throw;
        }

        if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
        return outcome;
    }

    // Checks the registration, repairs its party, and binds the peer in one game-thread step.
    private (RejoinRepair Repair, Player Registration) RepairOnGameThread(
        NetPeer peer,
        Player player,
        Func<bool> isWaitAbandoned)
    {
        // A retirement with an heir or a deletion queued ahead of this step can replace the registration the caller
        // read, and restoring its retired hero would build a party nobody plays
        if (!playerManager.IsCurrentRegistration(player)) return (RejoinRepair.RegistrationChanged, player);

        if (!objectManager.TryGetObjectWithLogging(player.HeroId, out Hero _))
        {
            return playerManager.RemovePlayer(player)
                ? (RejoinRepair.HeroMissing, player)
                : (RejoinRepair.RegistrationChanged, player);
        }

        if (!playerPartyRestorer.TryRestore(player, out var restoredPlayer)) return (RejoinRepair.NotRecoverable, player);
        if (!ReferenceEquals(restoredPlayer, player))
        {
            if (!playerManager.ReplacePlayer(player, restoredPlayer)) return (RejoinRepair.NotRecoverable, player);

            // Sent in the same game thread step as the swap, so a later heir swap or deletion reaches clients after it
            network.SendAllBut(peer, new NetworkPlayerRegistrationUpdated(restoredPlayer));
        }

        if (isWaitAbandoned()) return (RejoinRepair.PeerDisconnected, restoredPlayer);

        if (peer.ConnectionState != ConnectionState.Connected)
        {
            PublishOfflineParking(restoredPlayer.ControllerId, $"peer {peer.Id} disconnected during rejoin repair");
            return (RejoinRepair.PeerDisconnected, restoredPlayer);
        }

        return playerManager.TrySetPeer(restoredPlayer, peer)
            ? (RejoinRepair.Ready, restoredPlayer)
            : (RejoinRepair.RegistrationChanged, restoredPlayer);
    }

    private void PublishOfflineParking(string controllerId, string reason)
    {
        if (playerManager.TryGetPlayer(controllerId, out var current))
            messageBroker.Publish(this, new OfflinePlayerPartyParkingRequested(current, reason));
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
