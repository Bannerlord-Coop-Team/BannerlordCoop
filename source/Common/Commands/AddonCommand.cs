using Coop.Api.Commands;
using System;

namespace Common.Commands;

/// <summary>
/// A command from a mod's coop addon. The command registry creates it, so one that fails is skipped instead of stopping co-op.
/// </summary>
public sealed class AddonCommand
{
    public AddonCommand(Func<ICoopCommand> create, Action<Exception> reportFailure)
    {
        Create = create;
        ReportFailure = reportFailure;
    }

    public Func<ICoopCommand> Create { get; }

    /// <summary>Called with the exception when the registry skips the command.</summary>
    public Action<Exception> ReportFailure { get; }
}
