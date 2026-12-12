using System;
using System.Reflection;

namespace Coop.Api;

/// <summary>
/// Resolves co-op services from a static Harmony patch, which can't take constructor dependencies. Handlers and
/// commands take theirs through their constructor instead.
/// </summary>
public static class CoopServices
{
    private static Func<Type, object> resolver;

    /// <summary>
    /// The <c>Coop.Api</c> version of the co-op that's running. It can be newer than the
    /// <see cref="CoopAddon.CurrentApiVersion"/> an addon was built against, which is fixed when the addon compiles.
    /// </summary>
    public static int ApiVersion => CoopAddon.CurrentApiVersion;

    /// <summary>The running co-op's build version. Co-op stamps the same version on Coop.Api as on itself.</summary>
    public static string CoopVersion { get; } = typeof(CoopServices).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

    /// <summary>Resolves <typeparamref name="T"/> from the running session; false when no session runs.</summary>
    public static bool TryResolve<T>(out T service) where T : class
    {
        service = resolver?.Invoke(typeof(T)) as T;
        return service != null;
    }

    // Co-op points this at its active session scope once, when it builds its first session container.
    internal static void SetResolver(Func<Type, object> sessionResolver)
    {
        resolver = sessionResolver;
    }
}
