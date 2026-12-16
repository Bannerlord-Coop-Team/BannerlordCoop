using Xunit;

namespace GameInterface.Tests;

/// <summary>Serializes tests that use Bannerlord's shared ViewModel property cache.</summary>
[CollectionDefinition(nameof(ViewModelCacheCollection), DisableParallelization = true)]
public sealed class ViewModelCacheCollection { }
