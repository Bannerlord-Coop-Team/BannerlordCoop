using Common.Logging;
using Coop.Api;
using Serilog;
using System;

namespace GameInterface.Services.Addons.Api;

/// <inheritdoc cref="ICoopLogger"/>
internal class CoopLogger : ICoopLogger
{
    private readonly ILogger logger;
    private readonly string prefix;

    /// <param name="moduleId">The module that ships <paramref name="type"/>, or null to log its assembly's name instead.</param>
    public CoopLogger(Type type, string moduleId)
    {
        logger = LogManager.GetLogger(type);
        string name = moduleId ?? type.Assembly.GetName().Name;
        // Braces are escaped so the module id isn't read as a template property.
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
