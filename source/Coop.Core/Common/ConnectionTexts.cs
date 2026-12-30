using TaleWorlds.Localization;

namespace Coop.Core.Common;

/// <summary>
/// Connection and loading text used from more than one place in Coop.Core and Coop. Unrendered, so each caller renders on the game thread.
/// </summary>
public static class ConnectionTexts
{
    public static TextObject HostingTitle => new TextObject("{=str_coop_connection_hosting_title}Hosting Coop Server");
    public static TextObject JoiningCampaignTitle => new TextObject("{=str_coop_connection_joining_campaign}Joining Coop Campaign");
    public static TextObject LoadingHostCampaignTitle => new TextObject("{=str_coop_connection_loading_host_campaign}Loading Host Campaign");
    public static TextObject ClientStoppedReason => new TextObject("{=str_coop_connection_client_stopped}Client has been stopped");
    public static TextObject ApplyingPatches => new TextObject("{=str_coop_connection_applying_patches}Applying patches...");
    public static TextObject RegisteringCampaignObjects => new TextObject("{=str_coop_connection_registering_campaign_objects}Registering campaign objects...");
    public static TextObject ApplyingObjectLifetimes => new TextObject("{=str_coop_connection_applying_object_lifetimes}Applying synced object lifetimes...");
    public static TextObject StartRefused => new TextObject("{=str_coop_connection_start_refused}" +
        "Another co-op session is still starting; try joining again shortly");
    public static TextObject ServerRestarting => new TextObject("{=str_coop_connection_server_restarting}" +
        "The server is restarting. Try again in a few minutes.");

    /// <summary>The connecting screen's line while a waking server reports its boot progress.</summary>
    public static TextObject WakingServer(byte progress)
    {
        var text = new TextObject("{=str_coop_connection_waking_server}Waking Server {PROGRESS}%");
        text.SetTextVariable("PROGRESS", progress);
        return text;
    }
}
