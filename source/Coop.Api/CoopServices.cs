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

    /// <summary>True when a session runs and this process is its server.</summary>
    public static bool IsServer => TryResolve<ICoopRole>(out var role) && role.IsServer;

    /// <summary>True when a session runs and this process is one of its clients.</summary>
    public static bool IsClient => TryResolve<ICoopRole>(out var role) && role.IsClient;

    /// <summary>
    /// Check this first in a prefix that blocks a method, and let the method run when it's true. True when no session
    /// runs, otherwise <see cref="ICoopPatchPolicy.IsOriginalAllowed"/>.
    /// </summary>
    public static bool IsOriginalAllowed() => !TryResolve<ICoopPatchPolicy>(out var policy) || policy.IsOriginalAllowed();

    /// <summary>Resolves <typeparamref name="T"/> from the running session; false when no session runs.</summary>
    public static bool TryResolve<T>(out T service) where T : class
    {
        service = resolver?.Invoke(typeof(T)) as T;
        return service != null;
    }

    /// <summary>
    /// For unit tests: makes <see cref="TryResolve{T}"/>, and so <see cref="IsServer"/>, <see cref="IsClient"/> and
    /// <see cref="IsOriginalAllowed"/>, use <paramref name="testResolver"/> until the returned scope is disposed, which
    /// restores the previous one. It's process-wide, so tests that use it can't run in parallel with each other.
    /// </summary>
    /// <param name="testResolver">Returns a fake for each service type, or null for one the test doesn't provide.</param>
    public static IDisposable UseResolver(Func<Type, object> testResolver)
    {
        var scope = new ResolverScope(resolver);
        resolver = testResolver;
        return scope;
    }

    // Co-op points this at its active session scope once, before it builds its first session container.
    internal static void SetResolver(Func<Type, object> sessionResolver)
    {
        resolver = sessionResolver;
    }

    private sealed class ResolverScope : IDisposable
    {
        private readonly Func<Type, object> previous;

        public ResolverScope(Func<Type, object> previous)
        {
            this.previous = previous;
        }

        public void Dispose() => resolver = previous;
    }
}
