using Common.Logging;
using Serilog;
using System;
using System.IO;
using System.Linq;
using System.Reflection;

namespace GameInterface.Services.Modules;

/// <summary>
/// Loads an optional assembly, a coop naval assembly or a mod's coop addon, so a stale, partial or corrupt file reads as unloadable instead of throwing.
/// </summary>
public interface IOptionalAssemblyLoader
{
    /// <summary>Loads <paramref name="file"/> and resolves all of its types; false when the file is missing or fails to load.</summary>
    bool TryLoad(string file, out Assembly assembly);

    /// <summary>
    /// Loads <paramref name="file"/> without resolving its types; false, with the reason in <paramref name="failure"/>,
    /// when the file is missing or isn't a loadable assembly.
    /// </summary>
    bool TryOpen(string file, out Assembly assembly, out string failure);
}

/// <inheritdoc cref="IOptionalAssemblyLoader"/>
public class OptionalAssemblyLoader : IOptionalAssemblyLoader
{
    private static readonly ILogger Logger = LogManager.GetLogger<OptionalAssemblyLoader>();

    private readonly string assemblyDirectory;

    // Takes the folder the assembly ships in, the coop bin folder for naval or a module's bin folder for an addon.
    public OptionalAssemblyLoader(string assemblyDirectory)
    {
        this.assemblyDirectory = assemblyDirectory;
    }

    /// <inheritdoc/>
    public bool TryLoad(string file, out Assembly assembly)
    {
        if (TryOpen(file, out assembly, out _) && TryResolveTypes(assembly, out _)) return true;

        assembly = null;
        return false;
    }

    /// <inheritdoc/>
    public bool TryOpen(string file, out Assembly assembly, out string failure)
    {
        assembly = null;
        failure = null;
        string path = Path.Combine(assemblyDirectory, file);
        if (!File.Exists(path))
        {
            failure = "the file is missing";
            return false;
        }

        try
        {
            // LoadFrom refuses a file carrying Windows' download mark, which the coop DLLs bound by reference load despite.
            assembly = Assembly.UnsafeLoadFrom(path);
            return true;
        }
        catch (Exception e) when (IsLoadFailure(e))
        {
            failure = Describe(e);
            Logger.Warning("Could not load {File}: {Reason}", file, failure);
            return false;
        }
    }

    /// <summary>
    /// Resolves all of <paramref name="assembly"/>'s types; false, with the reason in <paramref name="failure"/>, when a
    /// dependency is missing or mismatched.
    /// </summary>
    public static bool TryResolveTypes(Assembly assembly, out string failure)
    {
        failure = null;
        try
        {
            // Resolving every type surfaces a missing or mismatched dependency here instead of during module registration.
            assembly.GetTypes();
            return true;
        }
        catch (Exception e) when (IsLoadFailure(e))
        {
            failure = Describe(e);
            Logger.Warning("Could not load {File}: {Reason}", Path.GetFileName(assembly.Location), failure);
            return false;
        }
    }

    /// <summary>
    /// Reads <paramref name="assembly"/>'s <typeparamref name="T"/>, null when it has none; false, with the reason in
    /// <paramref name="failure"/>, when another of its assembly attributes comes from a missing assembly, which fails the read.
    /// </summary>
    public static bool TryGetAttribute<T>(Assembly assembly, out T attribute, out string failure) where T : Attribute
    {
        failure = null;
        try
        {
            attribute = assembly.GetCustomAttribute<T>();
            return true;
        }
        catch (Exception e) when (IsLoadFailure(e))
        {
            failure = Describe(e);
            Logger.Warning("Could not load {File}: {Reason}", Path.GetFileName(assembly.Location), failure);
            attribute = null;
            return false;
        }
    }

    // The failures a bad image, a missing dependency or an unreadable file raise while loading.
    private static bool IsLoadFailure(Exception e) =>
        e is BadImageFormatException
        || e is IOException
        || e is UnauthorizedAccessException
        || e is ReflectionTypeLoadException
        || e is TypeLoadException;

    // The load error, with the first loader exception when a type failed to resolve.
    private static string Describe(Exception e)
    {
        if (!(e is ReflectionTypeLoadException typeLoad)) return e.Message;

        var first = typeLoad.LoaderExceptions.FirstOrDefault(loaderException => loaderException != null);
        return first?.Message ?? e.Message;
    }
}
