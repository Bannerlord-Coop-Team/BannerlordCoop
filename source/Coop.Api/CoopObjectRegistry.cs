using System;
using System.Collections.Generic;
using System.Reflection;

namespace Coop.Api;

/// <summary>
/// Gives instances of an addon's own type <typeparamref name="T"/> co-op ids, so messages and AutoSync can name them on
/// every machine. Co-op finds every subclass in an addon assembly.
/// </summary>
public abstract class CoopObjectRegistry<T> where T : class
{
    private Action<string, T> registerExisting;

    /// <summary>
    /// The constructors that create <typeparamref name="T"/>. When one runs on the server, the new instance gets an id
    /// and every client creates its copy under that id. Only the server should create instances. None by default, for
    /// a type every machine creates itself; return <see cref="AllConstructors"/> to cover every constructor.
    /// </summary>
    public virtual IEnumerable<MethodBase> Constructors => Array.Empty<MethodBase>();

    /// <summary>The methods that destroy an instance. When one runs on the server, clients destroy their copy. None by default.</summary>
    public virtual IEnumerable<MethodBase> DestroyMethods => Array.Empty<MethodBase>();

    /// <summary>
    /// Registers the instances that exist when a session starts, with <see cref="RegisterExistingObject"/>. Every
    /// machine must give each instance the same id, for example from its position in a list loaded in the same order.
    /// Registers nothing by default.
    /// </summary>
    public virtual void RegisterAllObjects() { }

    /// <summary>Runs on the server after a new instance got <paramref name="id"/>.</summary>
    public virtual void OnServerCreated(T obj, string id) { }

    /// <summary>Runs on the server after an instance was destroyed.</summary>
    public virtual void OnServerDestroyed(T obj, string id) { }

    /// <summary>
    /// Runs on a client after it created its copy of a server instance. The copy is made without running a constructor,
    /// so set up anything the constructor would have here.
    /// </summary>
    public virtual void OnClientCreated(T obj, string id) { }

    /// <summary>Runs on a client after it destroyed its copy of a server instance.</summary>
    public virtual void OnClientDestroyed(T obj, string id) { }

    /// <summary>Every instance constructor <typeparamref name="T"/> declares, for <see cref="Constructors"/>.</summary>
    protected static IEnumerable<MethodBase> AllConstructors() =>
        typeof(T).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);

    /// <summary>Registers an instance that already exists under <paramref name="id"/>, which co-op prefixes with the type name.</summary>
    protected void RegisterExistingObject(string id, T obj)
    {
        if (registerExisting == null)
            throw new InvalidOperationException($"{GetType().Name} can only register objects while co-op runs it.");

        registerExisting(id, obj);
    }

    // Co-op points this at its own registry, which owns the object manager.
    internal void SetRegistrar(Action<string, T> register)
    {
        registerExisting = register;
    }
}
