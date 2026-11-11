using Common.Logging;
using Coop.Api;
using Serilog;
using System;
using System.IO;
using System.Reflection;

namespace GameInterface.Services.Addons.Api;

/// <inheritdoc cref="ICoopLogger"/>
internal class CoopLogger : ICoopLogger
{
    private readonly ILogger logger;
    private readonly string prefix;

    public CoopLogger(Type type)
    {
        logger = LogManager.GetLogger(type);
        // Braces are escaped so the module name isn't read as a template property.
        prefix = $"[{ModuleNameOf(type.Assembly).Replace("{", "{{").Replace("}", "}}")}] ";
    }

    public void Debug(string messageTemplate, params object[] args) => logger.Debug(prefix + messageTemplate, args);

    public void Information(string messageTemplate, params object[] args) => logger.Information(prefix + messageTemplate, args);

    public void Warning(string messageTemplate, params object[] args) => logger.Warning(prefix + messageTemplate, args);

    public void Warning(Exception exception, string messageTemplate, params object[] args) => logger.Warning(exception, prefix + messageTemplate, args);

    public void Error(string messageTemplate, params object[] args) => logger.Error(prefix + messageTemplate, args);

    public void Error(Exception exception, string messageTemplate, params object[] args) => logger.Error(exception, prefix + messageTemplate, args);

    // Addons load from <module>\bin\<platform>\, so the module is the folder above bin.
    private static string ModuleNameOf(Assembly assembly)
    {
        string binFolder = string.IsNullOrEmpty(assembly.Location) ? null : Path.GetDirectoryName(Path.GetDirectoryName(assembly.Location));
        if (binFolder != null && string.Equals(Path.GetFileName(binFolder), "bin", StringComparison.OrdinalIgnoreCase))
            return Path.GetFileName(Path.GetDirectoryName(binFolder));

        return assembly.GetName().Name;
    }
}
