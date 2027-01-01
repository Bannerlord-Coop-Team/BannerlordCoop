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
    /// <summary>
    /// The constructors that create <typeparamref name="T"/>. When one runs on the server, the new instance gets an id
    /// and every client creates its copy under that id. Only the server should create instances. None by default, for
    /// a type every machine creates itself; return <see cref="AllConstructors"/> to cover every constructor.
    /// </summary>
    public virtual IEnumerable<MethodBase> Constructors => Array.Empty<MethodBase>();

    /// <summary>
    /// The instance methods of <typeparamref name="T"/> or a subclass that destroy the instance they run on, such as a
    /// <c>Close()</c>. When one runs on the server, clients destroy their copy. None by default.
    /// </summary>
    public virtual IEnumerable<MethodBase> DestroyMethods => Array.Empty<MethodBase>();

    /// <summary>
    /// Registers the instances that exist when a session starts, by calling <paramref name="registerExisting"/> with
    /// each one's id, which co-op prefixes with the type name. Every machine must give each instance the same id, for
    /// example from its position in a list loaded in the same order. Registers nothing by default.
    /// </summary>
    public virtual void RegisterAllObjects(Action<string, T> registerExisting) { }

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
}
