using GameInterface.Localization;
using GameInterface.Services.BugReporting.Messages;
using System;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace GameInterface.Services.UI.BugReporting;

/// <summary>Backs the in-game bug-report button and submission form.</summary>
internal sealed class BugReportVM : ViewModel
{
    private static TextObject SendFailedText => new TextObject("{=str_coop_bugreport_send_failed}The bug report could not be sent.");

    private readonly Func<string, string, bool> submit;
    private string summary = string.Empty;
    private string description = string.Empty;
    private string validationMessage = string.Empty;
    private bool isFormVisible;
    private bool isPresentationVisible;

    public BugReportVM(Func<string, string, bool> submit)
    {
        if (submit == null) throw new ArgumentNullException(nameof(submit));
        this.submit = submit;
    }

    public event Action CloseRequested;
    public event Action OpenRequested;
    public event Action Submitted;

    [DataSourceProperty]
    public string ButtonText => CoopMenuTexts.ReportBug.ToString();

    [DataSourceProperty]
    public string TitleText => CoopMenuTexts.ReportBug.ToString();

    [DataSourceProperty]
    public string DisclosureText => new TextObject(
        "{=str_coop_bugreport_disclosure}Your network ID, summary, and description will be published in a public GitHub issue. " +
        "Included logs are available through public links, with no guaranteed remote expiry.").ToString();

    [DataSourceProperty]
    public string SummaryLabel => new TextObject("{=str_coop_bugreport_summary}Summary").ToString();

    [DataSourceProperty]
    public string DescriptionLabel => new TextObject("{=str_coop_bugreport_description}Description").ToString();

    [DataSourceProperty]
    public string SubmitButtonText => SharedTexts.Submit.ToString();

    [DataSourceProperty]
    public string CancelButtonText => SharedTexts.Cancel.ToString();

    [DataSourceProperty]
    public int MaximumSummaryLength => NetworkRequestBugReport.MaximumSummaryLength;

    [DataSourceProperty]
    public int MaximumDescriptionLength => NetworkRequestBugReport.MaximumDescriptionLength;

    [DataSourceProperty]
    public bool IsButtonVisible => IsPresentationVisible && !IsFormVisible;

    [DataSourceProperty]
    public bool IsFormVisible
    {
        get => isFormVisible;
        private set
        {
            if (isFormVisible == value) return;
            isFormVisible = value;
            OnPropertyChanged(nameof(IsFormVisible));
            OnPropertyChanged(nameof(IsButtonVisible));
        }
    }

    [DataSourceProperty]
    public bool IsPresentationVisible
    {
        get => isPresentationVisible;
        private set
        {
            if (isPresentationVisible == value) return;
            isPresentationVisible = value;
            OnPropertyChanged(nameof(IsPresentationVisible));
            OnPropertyChanged(nameof(IsButtonVisible));
        }
    }

    [DataSourceProperty]
    public string Summary
    {
        get => summary;
        set
        {
            value ??= string.Empty;
            if (summary == value) return;
            summary = value;
            OnPropertyChanged(nameof(Summary));
        }
    }

    [DataSourceProperty]
    public string Description
    {
        get => description;
        set
        {
            value ??= string.Empty;
            if (description == value) return;
            description = value;
            OnPropertyChanged(nameof(Description));
        }
    }

    [DataSourceProperty]
    public string ValidationMessage
    {
        get => validationMessage;
        private set
        {
            if (validationMessage == value) return;
            validationMessage = value;
            OnPropertyChanged(nameof(ValidationMessage));
            OnPropertyChanged(nameof(HasValidationMessage));
        }
    }

    [DataSourceProperty]
    public bool HasValidationMessage => !string.IsNullOrEmpty(ValidationMessage);

    public void ActionOpen()
    {
        ValidationMessage = string.Empty;
        IsFormVisible = true;
        OpenRequested?.Invoke();
    }

    public void ActionClose()
    {
        IsFormVisible = false;
        ValidationMessage = string.Empty;
        CloseRequested?.Invoke();
    }

    public void ActionSubmit()
    {
        var normalizedSummary = (Summary ?? string.Empty).Trim();
        var normalizedDescription = (Description ?? string.Empty).Trim();
        if (normalizedSummary.Length == 0)
        {
            ValidationMessage = new TextObject("{=str_coop_bugreport_enter_summary}Enter a summary.").ToString();
            return;
        }
        if (normalizedDescription.Length == 0)
        {
            ValidationMessage = new TextObject("{=str_coop_bugreport_enter_description}Enter a description.").ToString();
            return;
        }

        try
        {
            if (!submit(normalizedSummary, normalizedDescription)) return;
        }
        catch (ArgumentException exception)
        {
            ValidationMessage = exception.Message;
            return;
        }
        catch (Exception)
        {
            SetSubmissionFailed();
            return;
        }

        CompleteSubmission();
    }

    internal void CompleteSubmission()
    {
        Summary = string.Empty;
        Description = string.Empty;
        IsFormVisible = false;
        ValidationMessage = string.Empty;
        Submitted?.Invoke();
    }

    internal void DiscardSubmission()
    {
        Summary = string.Empty;
        Description = string.Empty;
        ActionClose();
    }

    internal void SetSubmissionError(string message)
    {
        ValidationMessage = message;
    }

    internal void SetSubmissionFailed()
    {
        ValidationMessage = SendFailedText.ToString();
    }

    internal void SetPresentationVisible(bool visible)
    {
        IsPresentationVisible = visible;
        if (!visible && IsFormVisible) ActionClose();
    }
}
