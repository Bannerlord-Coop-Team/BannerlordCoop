using System;

namespace GameInterface.Services.UI.MainMenuNotices;

/// <summary>
/// One notice from the bannerlordcoop.com manifest, with its image url resolved against the manifest url.
/// </summary>
public class MainMenuNotice
{
    public MainMenuNotice(string id, int order, Uri imageUrl, string caption, Uri linkUrl)
    {
        Id = id;
        Order = order;
        ImageUrl = imageUrl;
        Caption = caption;
        LinkUrl = linkUrl;
    }

    public string Id { get; }
    public int Order { get; }
    public Uri ImageUrl { get; }
    public string Caption { get; }
    public Uri LinkUrl { get; }

    // The id is limited to [a-z0-9-], so it is safe as a file name in the cache folder.
    public string ImageFileName => Id + ".png";
}
