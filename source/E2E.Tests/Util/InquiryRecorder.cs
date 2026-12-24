using Common.Util;
using E2E.Tests.Environment.Instance;
using HarmonyLib;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Library;

namespace E2E.Tests.Util;

/// <summary>
/// Records the popups every machine shows, and tells vanilla whether one is still on screen.
/// </summary>
internal sealed class InquiryRecorder : IDisposable
{
    // The publicized event clashes with its own field, so it is only reachable by reflection
    private static readonly EventInfo ShowInquiry = typeof(InformationManager).GetEvent("OnShowInquiry")!;
    private static readonly EventInfo HideInquiry = typeof(InformationManager).GetEvent("OnHideInquiry")!;

    private readonly Func<bool> previousCheck = InformationManager.IsAnyInquiryActiveInternal;
    private readonly Action<InquiryData, bool, bool> show;
    private readonly Action hide;

    public List<InquiryData> Shown { get; } = new();
    public bool OnScreen { get; private set; }
    // The main menu has the same popup manager and no campaign
    public bool OnMainMenu { get; set; }

    public InquiryRecorder()
    {
        show = (inquiry, _, _) =>
        {
            Shown.Add(inquiry);
            OnScreen = true;
        };
        hide = () => OnScreen = false;
        ShowInquiry.AddEventHandler(null, show);
        HideInquiry.AddEventHandler(null, hide);
        InformationManager.IsAnyInquiryActiveInternal = () => OnScreen;
    }

    // A frame of vanilla's popup manager on a client with this popup on screen, returning the popups still queued behind it
    public InquiryData[] TickManager(EnvironmentInstance client, InquiryData active, params InquiryData[] queued)
    {
        var type = AccessTools.TypeByName("TaleWorlds.MountAndBlade.GauntletUI.GauntletQueryManager");
        var activeField = AccessTools.Field(type, "_activeQueryData");
        var queueField = AccessTools.Field(type, "_inquiryQueue");
        var manager = ObjectHelper.SkipConstructor(type);
        queueField.SetValue(manager, new Queue<Tuple<Type, object, bool, bool>>(
            queued.Select(inquiry => Tuple.Create(typeof(InquiryData), (object)inquiry, false, false))));
        activeField.SetValue(null, active);
        OnScreen = true;
        try
        {
            client.Call(() =>
            {
                // The call puts the client's campaign back afterwards
                if (OnMainMenu) Campaign.Current = null;
                AccessTools.Method(type, "OnLateTick").Invoke(manager, new object[] { 0f });
            });
        }
        finally
        {
            activeField.SetValue(null, null);
        }
        return ((Queue<Tuple<Type, object, bool, bool>>)queueField.GetValue(manager)!)
            .Select(item => (InquiryData)item.Item2).ToArray();
    }

    public void Dispose()
    {
        ShowInquiry.RemoveEventHandler(null, show);
        HideInquiry.RemoveEventHandler(null, hide);
        InformationManager.IsAnyInquiryActiveInternal = previousCheck;
    }
}
