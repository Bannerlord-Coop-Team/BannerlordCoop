using System.Reflection;
using TaleWorlds.Library;

namespace E2E.Tests.Util;

/// <summary>
/// Records the popups every machine shows.
/// </summary>
internal sealed class InquiryRecorder : IDisposable
{
    // The publicized event clashes with its own field, so it is only reachable by reflection
    private static readonly EventInfo ShowInquiry = typeof(InformationManager).GetEvent("OnShowInquiry")!;

    private readonly Action<InquiryData, bool, bool> show;

    public List<InquiryData> Shown { get; } = new();

    public InquiryRecorder()
    {
        show = (inquiry, _, _) => Shown.Add(inquiry);
        ShowInquiry.AddEventHandler(null, show);
    }

    public void Dispose() => ShowInquiry.RemoveEventHandler(null, show);
}
