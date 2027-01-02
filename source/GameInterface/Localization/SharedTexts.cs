using TaleWorlds.Localization;

namespace GameInterface.Localization;

/// <summary>
/// Generic player-facing words, defined once so every use shares one id.
/// A feature's own strings live in that feature's texts class.
/// Members are unrendered, so each caller renders where it displays, on the game thread.
/// </summary>
public static class SharedTexts
{
    public static TextObject Cancel => new TextObject("{=3CpNUnVl}Cancel");
    public static TextObject Back => new TextObject("{=E1OwmQFb}Back");
    public static TextObject Join => new TextObject("{=es0Y3Bxc}Join");
    public static TextObject Allow => new TextObject("{=str_coop_common_allow}Allow");
    public static TextObject Close => new TextObject("{=yQtzabbe}Close");
    public static TextObject Continue => new TextObject("{=DM6luo3c}Continue");
    public static TextObject Credits => new TextObject("{=ODQmOrIw}Credits");
    public static TextObject NoThanks => new TextObject("{=str_coop_common_no_thanks}No thanks");
    public static TextObject Submit => new TextObject("{=str_coop_common_submit}Submit");
    public static TextObject Refresh => new TextObject("{=str_coop_common_refresh}Refresh");
    public static TextObject Search => new TextObject("{=NLKmdNbt}Search");
    public static TextObject Previous => new TextObject("{=WXAaWZVf}Previous");
    public static TextObject Next => new TextObject("{=Rvr1bcu8}Next");
    public static TextObject Ok => new TextObject("{=yS7PvrTD}OK");
    public static TextObject Accept => new TextObject("{=Y94H6XnK}Accept");
    public static TextObject Decline => new TextObject("{=cOgmdp9e}Decline");
    public static TextObject Apply => new TextObject("{=BAaS5Dkc}Apply");

    /// <summary>
    /// A headline followed by its detail, such as a failure and its cause.
    /// </summary>
    public static TextObject HeadlineWithDetail(TextObject headline, TextObject detail) =>
        new TextObject("{HEADLINE} {DETAIL}")
            .SetTextVariable("HEADLINE", headline)
            .SetTextVariable("DETAIL", detail);
}
