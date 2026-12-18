using System;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.Library;

namespace E2E.Tests.Util;

/// <summary>Captures native prompts and their callbacks. Publicizer exposes a field with the same name as the event.</summary>
internal sealed class InquiryRecorder : IDisposable
{
    private readonly EventInfo showInquiry = typeof(InformationManager).GetEvent("OnShowInquiry")!;
    private readonly Action<InquiryData, bool, bool> record;
    public List<InquiryData> Items { get; } = new();

    public InquiryRecorder()
    {
        record = (inquiry, _, _) => Items.Add(inquiry);
        showInquiry.AddEventHandler(null, record);
    }

    public void Dispose() => showInquiry.RemoveEventHandler(null, record);
}
