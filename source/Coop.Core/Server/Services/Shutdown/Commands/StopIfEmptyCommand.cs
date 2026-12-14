using Common.Commands;
using Common.Logging;
using Coop.Core.Server.Connections;
using Serilog;
using System;

namespace Coop.Core.Server.Services.Shutdown.Commands;

/// <summary>Fences peer registration before asking the dedicated host for its normal saved exit.</summary>
internal sealed class StopIfEmptyCommand : ICoopCommand
{
    private static readonly ILogger Logger = LogManager.GetLogger<StopIfEmptyCommand>();

    private readonly IServerJoinAdmission admission;
    private readonly IConnectionCollection connections;
    private readonly ISavedServerStop savedServerStop;
    private readonly IServerShutdownCoordinator shutdown;
    // Shared by every invocation so the controller can correlate replies from this server run.
    private readonly string serverRunId = Guid.NewGuid().ToString("N");

    public StopIfEmptyCommand(IServerJoinAdmission admission, IConnectionCollection connections, ISavedServerStop savedServerStop,
        IServerShutdownCoordinator shutdown)
    {
        this.admission = admission;
        this.connections = connections;
        this.savedServerStop = savedServerStop;
        this.shutdown = shutdown;
    }

    public string Prefix => "coop.hosting";
    public string Name => "stop_if_empty";
    public string Description => "Saves and stops the dedicated server only when no peers are connected.";
    public CoopCommandSide Side => CoopCommandSide.Server;
    public IExpectedArgs[] ExpectedArgs => Array.Empty<IExpectedArgs>();

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (shutdown.Phase is ServerShutdownPhase.Countdown or ServerShutdownPhase.Draining or ServerShutdownPhase.Saving)
            return new CoopCommandResult(false, "A server restart is already scheduled.", "command_failed");

        if (!savedServerStop.IsServing)
            return new CoopCommandResult(false, "The dedicated host is not serving.", "command_failed");

        if (!admission.TryCloseForEmptyStop())
            return new CoopCommandResult(false, "Server is not accepting joins.", "command_failed");

        bool acceptedStop = false;
        try
        {
            // PlayerConnected adds to the roster synchronously inside TryAdmit on the poll thread.
            int peers = connections.GetSnapshot().Count;
            if (peers > 0) return new CoopCommandResult(true, $"occupied run={serverRunId} peers={peers}");

            var completion = new CoopCommandCompletion();
            acceptedStop = savedServerStop.TryRequestSavedExit(saved => CompleteSavedExit(saved, completion));
            if (!acceptedStop)
                return new CoopCommandResult(false, "The dedicated host refused the shutdown save.", "command_failed");

            Logger.Information("Maintenance stop accepted for server run {ServerRunId}", serverRunId);
            return new CoopCommandResult($"stopping run={serverRunId} peers=0", completion);
        }
        finally
        {
            if (!acceptedStop) admission.ReleaseEmptyStop();
        }
    }

    private void CompleteSavedExit(bool saved, CoopCommandCompletion completion)
    {
        if (saved)
        {
            completion.Complete(new CoopCommandResult(true, $"saved run={serverRunId} peers=0"));
            return;
        }

        admission.ReleaseEmptyStop();
        Logger.Warning("Maintenance save failed for server run {ServerRunId}; joins reopened", serverRunId);
        completion.Complete(new CoopCommandResult(false, $"save_failed run={serverRunId} peers=0", "command_failed"));
    }
}
