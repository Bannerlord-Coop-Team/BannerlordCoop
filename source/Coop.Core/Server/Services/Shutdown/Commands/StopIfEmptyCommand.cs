using Autofac;
using Common.Commands;
using Coop.Core.Server.Connections;
using System;
using System.Reflection;

namespace Coop.Core.Server.Services.Shutdown.Commands;

/// <summary>Fences peer registration before asking the dedicated host for its normal saved exit.</summary>
internal sealed class StopIfEmptyCommand : ICoopCommand, IDisposable
{
    private readonly ServerJoinAdmission admission;
    private readonly IConnectionCollection connections;
    private readonly Func<bool> isServing;
    private readonly Action<bool> requestStop;
    private readonly Func<Action, IDisposable> startTicker;
    private readonly string run = Guid.NewGuid().ToString("N");
    private IDisposable pendingSave;

    internal StopIfEmptyCommand(ServerJoinAdmission admission, IConnectionCollection connections,
        Func<bool> isServing, Action<bool> requestStop, Func<Action, IDisposable> startTicker)
    {
        this.admission = admission;
        this.connections = connections;
        this.isServing = isServing;
        this.requestStop = requestStop;
        this.startTicker = startTicker;
    }

    // The dedicated launcher is optional. Advertise this command only when its saved Stop is available.
    internal static void Register(ContainerBuilder builder, Type host)
    {
        const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var serving = host?.GetMethod("get_IsServing", flags, null, Type.EmptyTypes, null);
        var stop = host?.GetMethod("RequestStop", flags, null, new[] { typeof(bool) }, null);
        // Earlier hosts have both methods but exit even when saving fails.
        var cancelFailedStop = host?.GetMethod("CancelFailedStop", flags, null, Type.EmptyTypes, null);
        if (serving?.ReturnType != typeof(bool) || stop?.ReturnType != typeof(void) ||
            cancelFailedStop?.ReturnType != typeof(void)) return;
        var isServing = (Func<bool>)serving.CreateDelegate(typeof(Func<bool>));
        var requestStop = (Action<bool>)stop.CreateDelegate(typeof(Action<bool>));
        builder.Register(c => new StopIfEmptyCommand(c.Resolve<ServerJoinAdmission>(), c.Resolve<IConnectionCollection>(),
            isServing, requestStop, ServerShutdownCoordinator.StartTicker)).As<ICoopCommand>().InstancePerLifetimeScope();
    }

    public string Prefix => "coop.hosting";
    public string Name => "stop_if_empty";
    public string Description => "Saves and stops the dedicated server only when no peers are connected.";
    public CoopCommandSide Side => CoopCommandSide.Server;
    public IExpectedArgs[] ExpectedArgs => Array.Empty<IExpectedArgs>();

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        // Both the console and the save monitor run on the game thread. The network poll thread
        // finishes any already-admitted registration before TryCloseForEmptyStop returns.
        if (!isServing() || !admission.TryCloseForEmptyStop())
            return new CoopCommandResult(false, "Server is not accepting joins.", "command_failed");
        try
        {
            int peers = connections.GetSnapshot().Count;
            if (peers > 0) return new CoopCommandResult(true, $"occupied run={run} peers={peers}");

            pendingSave = startTicker(ReopenIfServing);
            requestStop(true);
            return isServing()
                ? new CoopCommandResult(false, "The dedicated host refused the shutdown save.", "command_failed")
                : new CoopCommandResult(true, $"stopping run={run} peers=0");
        }
        finally
        {
            if (pendingSave == null) admission.ReleaseEmptyStop();
            else ReopenIfServing();
        }
    }

    // On save failure the host resumes serving. Preserve any separate shutdown-countdown fence.
    private void ReopenIfServing()
    {
        if (pendingSave != null && isServing()) Dispose();
    }

    public void Dispose()
    {
        if (pendingSave == null) return;
        pendingSave.Dispose();
        pendingSave = null;
        admission.ReleaseEmptyStop();
    }
}
