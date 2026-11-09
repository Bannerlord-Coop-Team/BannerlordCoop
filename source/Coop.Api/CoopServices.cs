using System;

namespace Coop.Api;

/// <summary>
/// Resolves co-op services from a static Harmony patch, which can't take constructor dependencies. Handlers and
/// commands take theirs through their constructor instead.
/// </summary>
public static class CoopServices
{
    private static Func<Type, object> resolver;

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
