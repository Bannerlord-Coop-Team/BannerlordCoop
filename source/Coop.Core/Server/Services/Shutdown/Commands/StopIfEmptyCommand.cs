using Common.Commands;
using Coop.Core.Server.Connections;
using System;

namespace Coop.Core.Server.Services.Shutdown.Commands;

/// <summary>Fences peer registration before asking the dedicated host for its normal saved exit.</summary>
internal sealed class StopIfEmptyCommand : ICoopCommand
{
    private readonly IServerJoinAdmission admission;
    private readonly IConnectionCollection connections;
    private readonly ISavedServerStop host;
    private readonly IServerShutdownCoordinator shutdown;
    private readonly string run = Guid.NewGuid().ToString("N");

    public StopIfEmptyCommand(IServerJoinAdmission admission, IConnectionCollection connections, ISavedServerStop host,
        IServerShutdownCoordinator shutdown)
    {
        this.admission = admission;
        this.connections = connections;
        this.host = host;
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

        // PlayerConnected adds to the roster synchronously inside TryAdmit on the poll thread.
        if (!host.IsServing || !admission.TryCloseForEmptyStop())
            return new CoopCommandResult(false, "Server is not accepting joins.", "command_failed");

        bool acceptedStop = false;
        try
        {
            int peers = connections.GetSnapshot().Count;
            if (peers > 0) return new CoopCommandResult(true, $"occupied run={run} peers={peers}");

            var completion = new CoopCommandCompletion();
            acceptedStop = host.TryRequestSavedExit(saved =>
            {
                if (!saved)
                {
                    admission.ReleaseEmptyStop();
                    completion.Complete(new CoopCommandResult(false, $"save_failed run={run} peers=0", "command_failed"));
                    return;
                }

                completion.Complete(new CoopCommandResult(true, $"saved run={run} peers=0"));
            });
            if (!acceptedStop)
                return new CoopCommandResult(false, "The dedicated host refused the shutdown save.", "command_failed");

            return new CoopCommandResult($"stopping run={run} peers=0", completion);
        }
        finally
        {
            if (!acceptedStop) admission.ReleaseEmptyStop();
        }
    }
}
