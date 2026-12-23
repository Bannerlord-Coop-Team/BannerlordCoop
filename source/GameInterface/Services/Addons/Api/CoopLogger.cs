using Coop.Api;
using Serilog;
using System;

namespace GameInterface.Services.Addons.Api;

/// <inheritdoc cref="ICoopLogger"/>
internal class CoopLogger : ICoopLogger
{
    private readonly ILogger logger;
    private readonly string prefix;

    /// <param name="name">The addon's module id or assembly name, which starts every line.</param>
    public CoopLogger(ILogger logger, string name)
    {
        this.logger = logger;
        // Braces are escaped so the name isn't read as a template property.
        string escapedName = name.Replace("{", "{{").Replace("}", "}}");
        prefix = $"[{escapedName}] ";
    }

    public void Debug(string messageTemplate, params object[] args) => logger.Debug(prefix + messageTemplate, args);

    public void Information(string messageTemplate, params object[] args) => logger.Information(prefix + messageTemplate, args);

    public void Warning(string messageTemplate, params object[] args) => logger.Warning(prefix + messageTemplate, args);

    public void Warning(Exception exception, string messageTemplate, params object[] args) => logger.Warning(exception, prefix + messageTemplate, args);

    public void Error(string messageTemplate, params object[] args) => logger.Error(prefix + messageTemplate, args);

    public void Error(Exception exception, string messageTemplate, params object[] args) => logger.Error(exception, prefix + messageTemplate, args);
}
