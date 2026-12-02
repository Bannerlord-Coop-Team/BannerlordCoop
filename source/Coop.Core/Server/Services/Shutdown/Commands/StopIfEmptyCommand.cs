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
    private readonly string run = Guid.NewGuid().ToString("N");

    public StopIfEmptyCommand(IServerJoinAdmission admission, IConnectionCollection connections, ISavedServerStop host)
    {
        this.admission = admission;
        this.connections = connections;
        this.host = host;
    }

    public string Prefix => "coop.hosting";
    public string Name => "stop_if_empty";
    public string Description => "Saves and stops the dedicated server only when no peers are connected.";
    public CoopCommandSide Side => CoopCommandSide.Server;
    public IExpectedArgs[] ExpectedArgs => Array.Empty<IExpectedArgs>();

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        // The network poll thread finishes any already-admitted registration before the snapshot.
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
                if (!saved) admission.ReleaseEmptyStop();
                completion.Complete(saved
                    ? new CoopCommandResult(true, $"saved run={run} peers=0")
                    : new CoopCommandResult(false, $"save_failed run={run} peers=0", "command_failed"));
            });
            return acceptedStop
                ? new CoopCommandResult($"stopping run={run} peers=0", completion)
                : new CoopCommandResult(false, "The dedicated host refused the shutdown save.", "command_failed");
        }
        finally
        {
            if (!acceptedStop) admission.ReleaseEmptyStop();
        }
    }
}
