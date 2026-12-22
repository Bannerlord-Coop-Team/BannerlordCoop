using GameInterface.Services.UI.MainMenuNotices;
using System;
using System.Linq;
using Xunit;

namespace GameInterface.Tests.Services.UI;

public class MainMenuNoticeManifestParserTests
{
    private static readonly Uri ManifestUrl = new Uri("https://bannerlordcoop.com/notices/notices.json");

    private readonly MainMenuNoticeManifestParser parser = new MainMenuNoticeManifestParser();

    [Fact]
    public void TryParse_WebsiteManifest_ReturnsNoticesInOrderWithImagesFromTheManifestSite()
    {
        var json = Manifest(
            Notice("rent-a-server", 2, "/notices/rent-a-server.png", "Rent your own Co-op server", "https://bannerlordcoop.com/hosting"),
            Notice("vote-moddb", 1, "/notices/vote-moddb.png", "  Vote for Co-op on ModDB  ", "https://www.moddb.com/mods/bannerlord-coop"));

        Assert.True(parser.TryParse(json, ManifestUrl, out var notices));

        Assert.Collection(notices,
            notice =>
            {
                Assert.Equal("vote-moddb", notice.Id);
                Assert.Equal(new Uri("https://bannerlordcoop.com/notices/vote-moddb.png"), notice.ImageUrl);
                Assert.Equal("Vote for Co-op on ModDB", notice.Caption);
                Assert.Equal(new Uri("https://www.moddb.com/mods/bannerlord-coop"), notice.LinkUrl);
            },
            notice => Assert.Equal("rent-a-server", notice.Id));
    }

    [Fact]
    public void TryParse_PreviewManifest_ResolvesImagesAgainstThePreviewSite()
    {
        var previewUrl = new Uri("http://127.0.0.1:8123/notices/notices.json");
        var json = Manifest(Notice("vote-moddb", 1, "/notices/vote-moddb.png", "Vote", "https://www.moddb.com/mods/bannerlord-coop"));

        Assert.True(parser.TryParse(json, previewUrl, out var notices));

        Assert.Equal(new Uri("http://127.0.0.1:8123/notices/vote-moddb.png"), Assert.Single(notices).ImageUrl);
    }

    [Theory]
    [InlineData("https://competition.taleworlds.com/auth/steam?vote=28", true)]
    [InlineData("http://bannerlordcoop.com/hosting", false)]
    [InlineData("https://user@bannerlordcoop.com/hosting", false)]
    [InlineData("/hosting", false)]
    [InlineData("https://127.0.0.1/hosting", false)]
    public void TryParse_KeepsOnlyAbsoluteHttpsLinksWithADnsHostAndNoCredentials(string link, bool kept)
    {
        var json = Manifest(
            Notice("notice", 1, "/notices/notice.png", "Caption", link),
            Notice("valid", 2, "/notices/valid.png", "Valid", "https://bannerlordcoop.com/hosting"));

        Assert.True(parser.TryParse(json, ManifestUrl, out var notices));

        Assert.Equal(kept, notices.Any(notice => notice.Id == "notice"));
    }

    [Fact]
    public void TryParse_KeepsTheLinkAtTheLengthLimitAndSkipsTheLongerLink()
    {
        const string prefix = "https://bannerlordcoop.com/";
        var link = prefix + new string('a', MainMenuNoticeManifestParser.MaxLinkLength - prefix.Length);
        var json = Manifest(
            Notice("at-limit", 1, "/notices/a.png", "A", link),
            Notice("over-limit", 2, "/notices/b.png", "B", link + "a"));

        Assert.True(parser.TryParse(json, ManifestUrl, out var notices));

        Assert.Equal("at-limit", Assert.Single(notices).Id);
    }

    [Theory]
    [InlineData("{\"id\":\"Bad Id\",\"order\":1,\"imageUrl\":\"/notices/a.png\",\"caption\":\"c\",\"linkUrl\":\"https://bannerlordcoop.com/\"}")]
    [InlineData("{\"id\":\"../a\",\"order\":1,\"imageUrl\":\"/notices/a.png\",\"caption\":\"c\",\"linkUrl\":\"https://bannerlordcoop.com/\"}")]
    [InlineData("{\"id\":\"a\",\"order\":\"1\",\"imageUrl\":\"/notices/a.png\",\"caption\":\"c\",\"linkUrl\":\"https://bannerlordcoop.com/\"}")]
    [InlineData("{\"id\":\"a\",\"order\":1.5,\"imageUrl\":\"/notices/a.png\",\"caption\":\"c\",\"linkUrl\":\"https://bannerlordcoop.com/\"}")]
    [InlineData("{\"id\":\"a\",\"order\":1,\"imageUrl\":\"/notices/a.png\",\"caption\":\"   \",\"linkUrl\":\"https://bannerlordcoop.com/\"}")]
    [InlineData("{\"id\":\"a\",\"order\":1,\"imageUrl\":\"/notices/a.png\",\"caption\":\"two\\nlines\",\"linkUrl\":\"https://bannerlordcoop.com/\"}")]
    [InlineData("{\"id\":\"a\",\"order\":1,\"imageUrl\":\"https://cdn.example.com/a.png\",\"caption\":\"c\",\"linkUrl\":\"https://bannerlordcoop.com/\"}")]
    [InlineData("{\"id\":\"a\",\"order\":1,\"imageUrl\":\"//example.com/a.png\",\"caption\":\"c\",\"linkUrl\":\"https://bannerlordcoop.com/\"}")]
    [InlineData("{\"id\":\"a\",\"order\":1,\"imageUrl\":\"/notices/a.jpg\",\"caption\":\"c\",\"linkUrl\":\"https://bannerlordcoop.com/\"}")]
    [InlineData("\"not a notice\"")]
    public void TryParse_SkipsOnlyTheInvalidNotice(string invalidNotice)
    {
        var json = Manifest(invalidNotice, Notice("valid", 2, "/notices/valid.png", "Valid", "https://bannerlordcoop.com/hosting"));

        Assert.True(parser.TryParse(json, ManifestUrl, out var notices));

        Assert.Equal("valid", Assert.Single(notices).Id);
    }

    [Fact]
    public void TryParse_TooLongCaption_SkipsTheNotice()
    {
        var caption = new string('a', MainMenuNoticeManifestParser.MaxCaptionLength + 1);
        var json = Manifest(
            Notice("a", 1, "/notices/a.png", caption, "https://bannerlordcoop.com/"),
            Notice("valid", 2, "/notices/valid.png", "Valid", "https://bannerlordcoop.com/hosting"));

        Assert.True(parser.TryParse(json, ManifestUrl, out var notices));

        Assert.Equal("valid", Assert.Single(notices).Id);
    }

    [Fact]
    public void TryParse_EveryNoticeInvalid_IsAnUnusableManifest()
    {
        var json = Manifest(
            Notice("a", 1, "https://www.bannerlordcoop.com/notices/a.png", "A", "https://bannerlordcoop.com/"),
            Notice("b", 2, "/notices/b.jpg", "B", "https://bannerlordcoop.com/"));

        Assert.False(parser.TryParse(json, ManifestUrl, out var notices));
        Assert.Empty(notices);
    }

    [Fact]
    public void TryParse_ManifestWithAByteOrderMark_StillParses()
    {
        var json = "\uFEFF" + Manifest(Notice("a", 1, "/notices/a.png", "A", "https://bannerlordcoop.com/"));

        Assert.True(parser.TryParse(json, ManifestUrl, out var notices));

        Assert.Equal("a", Assert.Single(notices).Id);
    }

    [Fact]
    public void TryParse_SortsBeforeKeepingTenAndKeepsTheFirstOfADuplicateId()
    {
        var entries = Enumerable.Range(0, 12)
            .Reverse()
            .Select(i => Notice($"notice-{i:D2}", i, $"/notices/{i}.png", $"Caption {i}", "https://bannerlordcoop.com/"))
            .Append(Notice("notice-00", -1, "/notices/duplicate.png", "Duplicate", "https://bannerlordcoop.com/"))
            .ToArray();

        Assert.True(parser.TryParse(Manifest(entries), ManifestUrl, out var notices));

        var expectedIds = Enumerable.Range(0, 10).Select(i => $"notice-{i:D2}");
        Assert.Equal(expectedIds, notices.Select(notice => notice.Id));
        Assert.Equal("Caption 0", notices[0].Caption);
    }

    [Theory]
    [InlineData("<html>Bad gateway</html>")]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{\"version\":2,\"notices\":[]}")]
    [InlineData("{\"version\":\"1\",\"notices\":[]}")]
    [InlineData("{\"version\":1}")]
    [InlineData("{\"version\":1,\"notices\":{}}")]
    public void TryParse_UnusableManifest_ReturnsFalse(string json)
    {
        Assert.False(parser.TryParse(json, ManifestUrl, out var notices));
        Assert.Empty(notices);
    }

    [Fact]
    public void TryParse_EmptyNoticesList_IsAValidManifestWithNothingToShow()
    {
        Assert.True(parser.TryParse(Manifest(), ManifestUrl, out var notices));
        Assert.Empty(notices);
    }

    internal static string Manifest(params string[] notices) =>
        "{\"version\":1,\"notices\":[" + string.Join(",", notices) + "]}";

    internal static string Notice(string id, int order, string imageUrl, string caption, string linkUrl) =>
        "{\"id\":\"" + id + "\",\"order\":" + order + ",\"imageUrl\":\"" + imageUrl +
        "\",\"caption\":\"" + caption + "\",\"linkUrl\":\"" + linkUrl + "\"}";
}
