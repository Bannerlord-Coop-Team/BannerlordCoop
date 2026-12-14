using Common.Logging;
using Coop.Api;
using Serilog;
using System;
using System.IO;

namespace GameInterface.Services.Addons.Api;

/// <inheritdoc cref="ICoopLogger"/>
internal class CoopLogger : ICoopLogger
{
    private readonly ILogger logger;
    private readonly string prefix;

    public CoopLogger(Type type)
    {
        logger = LogManager.GetLogger(type);
        string moduleName = ModuleNameOf(type.Assembly.Location, type.Assembly.GetName().Name);
        // Braces are escaped so the module name isn't read as a template property.
        prefix = $"[{moduleName.Replace("{", "{{").Replace("}", "}}")}] ";
    }

    public void Debug(string messageTemplate, params object[] args) => logger.Debug(prefix + messageTemplate, args);

    public void Information(string messageTemplate, params object[] args) => logger.Information(prefix + messageTemplate, args);

    public void Warning(string messageTemplate, params object[] args) => logger.Warning(prefix + messageTemplate, args);

    public void Warning(Exception exception, string messageTemplate, params object[] args) => logger.Warning(exception, prefix + messageTemplate, args);

    public void Error(string messageTemplate, params object[] args) => logger.Error(prefix + messageTemplate, args);

    public void Error(Exception exception, string messageTemplate, params object[] args) => logger.Error(exception, prefix + messageTemplate, args);

    // Addons load from <module>\bin\<platform>\ or a subfolder of it, so the module is the folder above the nearest bin.
    internal static string ModuleNameOf(string assemblyLocation, string assemblyName)
    {
        if (string.IsNullOrEmpty(assemblyLocation)) return assemblyName;

        for (var folder = new DirectoryInfo(Path.GetDirectoryName(assemblyLocation)); folder.Parent != null; folder = folder.Parent)
        {
            if (string.Equals(folder.Name, "bin", StringComparison.OrdinalIgnoreCase)) return folder.Parent.Name;
        }

        return assemblyName;
    }
}
