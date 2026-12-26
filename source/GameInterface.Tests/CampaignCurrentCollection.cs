using Xunit;

namespace GameInterface.Tests;

/// <summary>
/// Serializes tests that temporarily replace the process-wide campaign.
/// </summary>
[CollectionDefinition(nameof(CampaignCurrentCollection), DisableParallelization = true)]
public sealed class CampaignCurrentCollection { }
