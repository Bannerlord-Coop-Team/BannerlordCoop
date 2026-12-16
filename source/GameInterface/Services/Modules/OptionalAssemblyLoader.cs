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
    /// <summary>Loads the assembly at <paramref name="path"/> and resolves all of its types; false when the file is missing or fails to load.</summary>
    bool TryLoad(string path, out Assembly assembly);

    /// <summary>
    /// Loads the assembly at <paramref name="path"/> without resolving its types; false, with the reason in
    /// <paramref name="failure"/>, when the file is missing or isn't a loadable assembly.
    /// </summary>
    bool TryOpen(string path, out Assembly assembly, out string failure);

    /// <summary>
    /// Resolves all of <paramref name="assembly"/>'s types; false, with the reason in <paramref name="failure"/>, when a
    /// dependency is missing or mismatched.
    /// </summary>
    bool TryResolveTypes(Assembly assembly, out string failure);

    /// <summary>
    /// Reads <paramref name="assembly"/>'s <typeparamref name="T"/>, null when it has none; false, with the reason in
    /// <paramref name="failure"/>, when another of its assembly attributes comes from a missing assembly, which fails the read.
    /// </summary>
    bool TryGetAttribute<T>(Assembly assembly, out T attribute, out string failure) where T : Attribute;
}

/// <inheritdoc cref="IOptionalAssemblyLoader"/>
public class OptionalAssemblyLoader : IOptionalAssemblyLoader
{
    private static readonly ILogger Logger = LogManager.GetLogger<OptionalAssemblyLoader>();

    /// <inheritdoc/>
    public bool TryLoad(string path, out Assembly assembly)
    {
        if (TryOpen(path, out assembly, out _) && TryResolveTypes(assembly, out _)) return true;

        assembly = null;
        return false;
    }

    /// <inheritdoc/>
    public bool TryOpen(string path, out Assembly assembly, out string failure)
    {
        assembly = null;
        failure = null;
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
            failure = LogFailure(path, e);
            return false;
        }
    }

    /// <inheritdoc/>
    public bool TryResolveTypes(Assembly assembly, out string failure)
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
            failure = LogFailure(assembly.Location, e);
            return false;
        }
    }

    /// <inheritdoc/>
    public bool TryGetAttribute<T>(Assembly assembly, out T attribute, out string failure) where T : Attribute
    {
        failure = null;
        try
        {
            attribute = assembly.GetCustomAttribute<T>();
            return true;
        }
        catch (Exception e) when (IsLoadFailure(e))
        {
            failure = LogFailure(assembly.Location, e);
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

    // Returns the reason it logged, which is the first loader exception's when a type failed to resolve.
    private static string LogFailure(string path, Exception e)
    {
        var typeLoad = e as ReflectionTypeLoadException;
        string failure = typeLoad?.LoaderExceptions.FirstOrDefault(loaderException => loaderException != null)?.Message ?? e.Message;
        Logger.Warning("Could not load {File}: {Reason}", Path.GetFileName(path), failure);
        return failure;
    }
}
