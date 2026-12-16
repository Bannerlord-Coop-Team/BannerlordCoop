using Coop.Api.Commands;
using System;

namespace Common.Commands;

/// <summary>
/// A command from a mod's coop addon. The command registry creates it, so one that fails is skipped instead of stopping co-op.
/// </summary>
public sealed class AddonCommand
{
    public AddonCommand(Type type, Func<ICoopCommand> create, Action<string> reportSkipped)
    {
        Type = type;
        Create = create;
        ReportSkipped = reportSkipped;
    }

    public Type Type { get; }
    public Func<ICoopCommand> Create { get; }

    /// <summary>Called with the reason when the registry skips the command.</summary>
    public Action<string> ReportSkipped { get; }
}
