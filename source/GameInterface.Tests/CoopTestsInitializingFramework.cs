using System.Runtime.CompilerServices;
using Xunit.Abstractions;
using Xunit.Sdk;

[assembly: Xunit.TestFramework("GameInterface.Tests.CoopTestsInitializingFramework", "GameInterface.Tests")]

namespace GameInterface.Tests;

/// <summary>
/// Runs the Coop.Tests module initializers before the first test, because a test that uses Agent before its action indices
/// are stubbed breaks Agent for the whole run.
/// </summary>
/// <remarks>
/// Not a module initializer, because E2E.Tests loads this assembly too and the Coop.Tests game loop crashes its run.
/// </remarks>
public sealed class CoopTestsInitializingFramework : XunitTestFramework
{
    public CoopTestsInitializingFramework(IMessageSink messageSink) : base(messageSink)
    {
        RuntimeHelpers.RunModuleConstructor(typeof(Coop.Tests.Mocks.TestNetwork).Module.ModuleHandle);
    }
}
