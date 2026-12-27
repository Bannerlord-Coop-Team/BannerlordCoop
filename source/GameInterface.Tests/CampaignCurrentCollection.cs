using Xunit;

namespace GameInterface.Tests;

/// <summary>
/// Serializes tests that temporarily change process-wide campaign state, such as the current campaign or the static
/// campaign time settings.
/// </summary>
[CollectionDefinition(nameof(CampaignCurrentCollection), DisableParallelization = true)]
public sealed class CampaignCurrentCollection { }
