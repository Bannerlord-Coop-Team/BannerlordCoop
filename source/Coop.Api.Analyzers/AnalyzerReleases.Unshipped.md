; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md
; COOP003 was removed before release. The id is reserved, so don't reuse it.

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
COOP001 | CoopApi | Error | NetworkMessageContractAnalyzer
COOP002 | CoopApi | Warning | GameThreadLookupAnalyzer
COOP004 | CoopApi | Warning | AllowOriginalsAnalyzer
COOP005 | CoopApi | Warning | MessageNamespaceAnalyzer
COOP006 | CoopApi | Warning | WeakSubscriptionAnalyzer
COOP007 | CoopApi | Error | AddonConstructorAnalyzer
COOP008 | CoopApi | Warning | AddonAssemblyNameAnalyzer
