using Coop.Api.Commands;
using GameInterface.Utils.Commands;
using System;

namespace GameInterface.Services.MobileParties.Commands;

/// <summary>Starts and stops the local movement trace of one party.</summary>
internal sealed class TracePartyMovementCommand : ICoopCommand
{
    private readonly ICommandObjectResolver resolver;
    private readonly IPartyMovementTracer tracer;

    public TracePartyMovementCommand(ICommandObjectResolver resolver, IPartyMovementTracer tracer)
    {
        this.resolver = resolver;
        this.tracer = tracer;
    }

    public string Prefix => "coop.debug.mobileparty";
    public string Name => "trace_movement";
    public string Description =>
        $"Logs one party's movement to the local co-op log every {PartyMovementTracer.SampleIntervalMs} ms and on movement changes.";
    public CoopCommandSide Side => CoopCommandSide.Both;
    public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
    {
        new ExpectedArgs("party_id", "Party name or id, or off to stop tracing."),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (string.Equals(args[0], "off", StringComparison.OrdinalIgnoreCase))
        {
            tracer.Stop("turned off");
            return new CoopCommandResult(true, "Stopped tracing party movement.");
        }

        if (!resolver.TryResolveMobileParty(args[0], out var party, out var error))
            return new CoopCommandResult(false, error, "command_failed");

        var partyId = resolver.DisplayId(party);
        if (!party.IsActive)
            return new CoopCommandResult(false, $"{partyId} is inactive, so it can't be traced.", "command_failed");

        tracer.Start(party);
        return new CoopCommandResult(true, $"Tracing movement of {partyId}.");
    }
}
