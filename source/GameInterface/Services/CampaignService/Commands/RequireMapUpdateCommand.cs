#if DEBUG
using Coop.Api.Commands;
using System;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.CampaignService.Commands;

/// <summary>
/// Clears the saved map scene checksums, so every client that joins afterwards runs vanilla's map update while it loads.
/// </summary>
public sealed class RequireMapUpdateCommand : ICoopCommand
{
    public string Prefix => "coop.debug.campaign";
    public string Name => "require_map_update";
    public string Description => "Makes clients that join from now on run the map update while they load. Saves keep the cleared checksums.";
    public CoopCommandSide Side => CoopCommandSide.Server;
    public IExpectedArgs[] ExpectedArgs { get; } = Array.Empty<IExpectedArgs>();

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        var campaign = Campaign.Current;
        if (campaign == null) return new CoopCommandResult(false, "No campaign is loaded.", "command_failed");

        // Campaign.CheckMapUpdate compares these with the loaded map scene, and join saves carry them to clients
        campaign._campaignMapSceneXmlCrc = 0;
        campaign._campaignMapSceneNavigationMeshCrc = 0;

        return new CoopCommandResult(true, "Cleared the saved map scene checksums. Clients that join now run the map update.");
    }
}
#endif
