using Xunit;

namespace GameInterface.Tests;

/// <summary>Serializes tests that register or create objects in the process-wide MBObjectManager.</summary>
[CollectionDefinition(nameof(MBObjectManagerCollection), DisableParallelization = true)]
public sealed class MBObjectManagerCollection { }
