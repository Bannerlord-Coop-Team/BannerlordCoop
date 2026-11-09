using Coop.Api;
using GameInterface.Services.ObjectManager;

namespace GameInterface.Services.Addons.Api;

/// <inheritdoc cref="ICoopObjects"/>
internal class CoopObjects : ICoopObjects
{
    private readonly IObjectManager objectManager;

    public CoopObjects(IObjectManager objectManager)
    {
        this.objectManager = objectManager;
    }

    public bool TryGetObject<T>(string id, out T obj) => objectManager.TryGetObject(id, out obj);

    public bool TryGetObjectWithLogging<T>(string id, out T obj) => objectManager.TryGetObjectWithLogging(id, out obj);

    public bool TryGetId(object obj, out string id) => objectManager.TryGetId(obj, out id);

    public bool TryGetIdWithLogging(object obj, out string id) => objectManager.TryGetIdWithLogging(obj, out id);
}
