using System;

namespace Coop.Api;

/// <summary>
/// Creates loggers that write to co-op's log. Keep one per class in a static field:
/// <c>private static readonly ICoopLogger Logger = CoopLogManager.GetLogger&lt;PingHandler&gt;();</c>
/// </summary>
public static class CoopLogManager
{
    private static Func<Type, ICoopLogger> factory;

    /// <summary>Creates a logger for <typeparamref name="T"/>. Outside co-op, such as in unit tests, it logs nothing.</summary>
    public static ICoopLogger GetLogger<T>() => GetLogger(typeof(T));

    /// <summary>Creates a logger for a static class, which can't be a type argument.</summary>
    public static ICoopLogger GetLogger(Type type) => factory?.Invoke(type) ?? NullLogger.Instance;

    // Co-op sets this before it loads any addon, so addon loggers created in static fields always get it.
    internal static void SetFactory(Func<Type, ICoopLogger> loggerFactory)
    {
        factory = loggerFactory;
    }

    private sealed class NullLogger : ICoopLogger
    {
        public static readonly NullLogger Instance = new NullLogger();

        public void Debug(string messageTemplate, params object[] args) { }
        public void Information(string messageTemplate, params object[] args) { }
        public void Warning(string messageTemplate, params object[] args) { }
        public void Warning(Exception exception, string messageTemplate, params object[] args) { }
        public void Error(string messageTemplate, params object[] args) { }
        public void Error(Exception exception, string messageTemplate, params object[] args) { }
    }
}
