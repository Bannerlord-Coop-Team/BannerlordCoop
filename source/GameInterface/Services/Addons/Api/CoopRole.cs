using Common;
using Coop.Api;

namespace GameInterface.Services.Addons.Api;

/// <inheritdoc cref="ICoopRole"/>
internal class CoopRole : ICoopRole
{
    public bool IsServer => ModInformation.IsServer;

    public bool IsClient => ModInformation.IsClient;
}
