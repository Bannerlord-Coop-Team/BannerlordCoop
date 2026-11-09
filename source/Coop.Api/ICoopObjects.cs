namespace Coop.Api;

/// <summary>
/// Looks up the network ids co-op gives game objects, so a message can name an object on every machine. Call it inside
/// <see cref="ICoopGameThread.RunSafe"/>, otherwise it can run before the object it looks for is registered.
/// </summary>
public interface ICoopObjects
{
    /// <summary>Finds the object registered under <paramref name="id"/>; false when there's none of type <typeparamref name="T"/>.</summary>
    bool TryGetObject<T>(string id, out T obj);

    /// <summary>Like <see cref="TryGetObject{T}"/>, and logs a miss.</summary>
    bool TryGetObjectWithLogging<T>(string id, out T obj);

    /// <summary>Finds the id <paramref name="obj"/> is registered under, to put in a message; false when it isn't registered.</summary>
    bool TryGetId(object obj, out string id);

    /// <summary>Like <see cref="TryGetId"/>, and logs a miss.</summary>
    bool TryGetIdWithLogging(object obj, out string id);
}
