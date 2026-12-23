using System.Collections.Generic;

namespace Coop.Api.Commands;

/// <summary>The arguments a command was run with, in order.</summary>
public interface ICoopCommandArgs : IReadOnlyList<string>
{
}
