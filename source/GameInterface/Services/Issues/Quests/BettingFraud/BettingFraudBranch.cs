namespace GameInterface.Services.Issues.Quests.BettingFraud;

/// <summary>The endings the thug's after tournament dialog can run.</summary>
internal enum BettingFraudBranch : byte
{
    Success,
    Fail,
    NotFixed,
    CounterOffer,
}
