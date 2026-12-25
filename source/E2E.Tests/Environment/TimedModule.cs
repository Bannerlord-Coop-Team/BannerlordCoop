using Autofac.Core;
using Autofac.Core.Registration;

namespace E2E.Tests.Environment;

/// <summary>
/// Registers another Autofac module unchanged and times it, including the modules it registers itself.
/// </summary>
internal sealed class TimedModule : IModule
{
    private readonly IModule module;

    public TimedModule(IModule module)
    {
        this.module = module;
    }

    public void Configure(IComponentRegistryBuilder componentRegistry)
    {
        using (SetupTimer.Measure($"module {module.GetType().Name}"))
        {
            module.Configure(componentRegistry);
        }
    }
}
