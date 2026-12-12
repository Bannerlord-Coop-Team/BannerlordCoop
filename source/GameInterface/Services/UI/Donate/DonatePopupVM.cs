using System;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace GameInterface.Services.UI.Donate;

/// <summary>
/// Backs the donation popup: a prompt above a vertical list of platform buttons and a close button.
/// </summary>
public class DonatePopupVM : ViewModel
{
    private readonly Action close;

    public DonatePopupVM(Action close)
    {
        this.close = close ?? throw new ArgumentNullException(nameof(close));
    }

    public string PromptText => new TextObject(
        "{=str_coop_donate_prompt}Bannerlord Coop is free and developed by volunteers.\n\n" +
        "Donations help cover servers, development tools, and other project costs so we can keep improving the mod.\n\n" +
        "If you enjoy the project and would like to support its development, consider donating.").ToString();
    public string PatreonButtonText => "Patreon";
    public string PayPalButtonText => "PayPal";
    public string BuyMeACoffeeButtonText => new TextObject("{=str_coop_donate_buy_coffee}Buy a Coffee").ToString();
    public string AfdianButtonText => "Afdian";
    public string BoostyButtonText => "Boosty";
    public string CloseButtonText => new TextObject("{=str_coop_common_close}Close").ToString();

    // Opens the general Patreon join page.
    public void ActionPatreon() => CommunityLinks.OpenPatreon();

    public void ActionPayPal()
    {
        System.Diagnostics.Process.Start("https://www.paypal.com/donate/?hosted_button_id=KHBSK4FXQ9GKS");
    }

    public void ActionBuyMeACoffee()
    {
        System.Diagnostics.Process.Start("https://buymeacoffee.com/bannerlordcoop");
    }

    public void ActionAfdian()
    {
        System.Diagnostics.Process.Start("https://ifdian.net/a/BannerlordCoop");
    }

    public void ActionBoosty()
    {
        System.Diagnostics.Process.Start("https://boosty.to/bannerlordcoop/donate");
    }

    public void ActionClose()
    {
        close();
    }
}
