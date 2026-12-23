using Common;
using Coop.Api.Commands;
using Common.Network;
using System;
using System.Globalization;

namespace Coop.Core.Server.Services.ServerLoad.Commands;

/// <summary>Lets the hosting controller report boot progress to joining clients, or reopen joins with done.</summary>
internal sealed class SetLoadProgressCommand : ICoopCommand
{
    private const string Usage = "Usage: coop.server.set_load_progress <0-100|done>";

    private readonly IServerLoadProgress loadProgress;

    public SetLoadProgressCommand(IServerLoadProgress loadProgress)
    {
        this.loadProgress = loadProgress;
    }

    public string Prefix => "coop.server";
    public string Name => "set_load_progress";
    public string Description => "Refuses joins with a Waking Server progress until done is sent.";
    public CoopCommandSide Side => CoopCommandSide.Server;

    public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
    {
        new ExpectedArgs("progress", "Load progress from 0 through 100, or done to accept joins.", isRequired: true),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (args.Count != 1) return Failed(Usage);

        if (string.Equals(args[0], "done", StringComparison.OrdinalIgnoreCase))
        {
            loadProgress.Complete();
            return new CoopCommandResult(true, "Server load complete; joins are accepted.");
        }

        if (!byte.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out byte progress) ||
            progress > ConnectionRejectPayload.MaxLoadProgress)
        {
            return Failed($"Progress must be a whole number from 0 through 100. {Usage}");
        }

        loadProgress.Report(progress);
        return new CoopCommandResult(true, $"Server load progress set to {progress}%.");
    }

    private static CoopCommandResult Failed(string output) => new CoopCommandResult(false, output, "command_failed");
}
