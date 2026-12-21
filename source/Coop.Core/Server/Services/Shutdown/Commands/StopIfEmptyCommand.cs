using Common.Commands;
using Common.Logging;
using Coop.Api.Commands;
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
        if (shutdown.IsRestartActive)
            return Failed("A server restart is already scheduled.");

        if (!savedServerStop.IsServing)
            return Failed("The dedicated host is not serving.");

        IDisposable emptyStopHold = admission.TryCloseForEmptyStop();
        if (emptyStopHold == null)
            return Failed("Server is not accepting joins.");

        bool acceptedStop = false;
        try
        {
            // TryCloseForEmptyStop waited for in-flight roster registration and blocks new joins before this count.
            int peers = connections.GetSnapshot().Count;
            if (peers > 0) return new CoopCommandResult(true, Reply("occupied", peers));

            var completion = new CoopCommandCompletion();
            acceptedStop = savedServerStop.TryRequestSavedExit(saved => CompleteSavedExit(saved, completion, emptyStopHold));
            if (!acceptedStop)
                return Failed("The dedicated host refused the shutdown save.");

            Logger.Information("Maintenance stop accepted for server run {ServerRunId}", serverRunId);
            return new DeferredCoopCommandResult(Reply("stopping", peers), completion);
        }
        finally
        {
            // Reopen joins if the server is occupied, the host refuses the save, or the request throws.
            if (!acceptedStop) emptyStopHold.Dispose();
        }
    }

    private string Reply(string state, int peers) => $"{state} run={serverRunId} peers={peers}";

    private static CoopCommandResult Failed(string output) => new CoopCommandResult(false, output, "command_failed");

    private void CompleteSavedExit(bool saved, CoopCommandCompletion completion, IDisposable emptyStopHold)
    {
        if (saved)
        {
            completion.Complete(new CoopCommandResult(true, Reply("saved", 0)));
            return;
        }

        emptyStopHold.Dispose();
        Logger.Warning("Maintenance save failed for server run {ServerRunId}; joins reopened", serverRunId);
        completion.Complete(Failed(Reply("save_failed", 0)));
    }
}
