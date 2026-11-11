using System;

namespace Coop.Api;

/// <summary>
/// Writes to co-op's log, <c>Coop_client.log</c> or <c>Coop_server.log</c>, with each message prefixed with the
/// addon's module name. Messages are Serilog message templates, such as <c>"Pinged by {HeroId}"</c>.
/// </summary>
public interface ICoopLogger
{
    /// <summary>Logs detail that's only useful while developing. Release builds of co-op don't write it.</summary>
    void Debug(string messageTemplate, params object[] args);

    /// <summary>Logs normal progress.</summary>
    void Information(string messageTemplate, params object[] args);

    /// <summary>Logs something unexpected that the addon recovered from.</summary>
    void Warning(string messageTemplate, params object[] args);

    /// <summary>Logs something unexpected that the addon recovered from, with the exception that caused it.</summary>
    void Warning(Exception exception, string messageTemplate, params object[] args);

    /// <summary>Logs a failure.</summary>
    void Error(string messageTemplate, params object[] args);

    /// <summary>Logs a failure, with the exception that caused it.</summary>
    void Error(Exception exception, string messageTemplate, params object[] args);
}
