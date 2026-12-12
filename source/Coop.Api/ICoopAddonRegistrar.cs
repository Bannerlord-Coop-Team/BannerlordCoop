namespace Coop.Api;

/// <summary>Registers an addon's own services, so its handlers and commands can take them in their constructors.</summary>
public interface ICoopAddonRegistrar
{
    /// <summary>A new instance for each class that takes it.</summary>
    void RegisterTransient<TService, TImplementation>() where TImplementation : class, TService;

    /// <summary>One <typeparamref name="TImplementation"/> for the whole session.</summary>
    void RegisterSingleton<TService, TImplementation>() where TImplementation : class, TService;
}
