using System.Diagnostics;
using System.Globalization;

namespace E2E.Tests.Environment;

/// <summary>
/// Writes how long each setup step of a test takes to the file named by E2E_SETUP_TIMINGS, and nothing when it's unset.
/// </summary>
internal static class SetupTimer
{
    private const string PathVariable = "E2E_SETUP_TIMINGS";

    private static readonly StreamWriter? Output = OpenOutput();
    private static readonly Dictionary<string, int> CallsByStep = new();

    /// <summary>Times <paramref name="step"/> until the returned object is disposed. Steps can be nested.</summary>
    public static IDisposable Measure(string step) => new Measurement(step);

    private static StreamWriter? OpenOutput()
    {
        string? path = System.Environment.GetEnvironmentVariable(PathVariable);
        // The test host can be stopped without running exit handlers, so every line is flushed.
        return string.IsNullOrEmpty(path) ? null : new StreamWriter(path) { AutoFlush = true };
    }

    private static void Write(string step, TimeSpan elapsed)
    {
        if (Output == null) return;

        lock (CallsByStep)
        {
            CallsByStep.TryGetValue(step, out int calls);
            CallsByStep[step] = ++calls;
            Output.WriteLine(string.Join("\t", step, calls.ToString(CultureInfo.InvariantCulture),
                elapsed.TotalMilliseconds.ToString("F3", CultureInfo.InvariantCulture)));
        }
    }

    private sealed class Measurement : IDisposable
    {
        private readonly string step;
        private readonly Stopwatch stopwatch = Stopwatch.StartNew();

        public Measurement(string step)
        {
            this.step = step;
        }

        public void Dispose() => Write(step, stopwatch.Elapsed);
    }
}
