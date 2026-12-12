using Xunit;

namespace GameInterface.Tests.Services.Save;

/// <summary>Serializes the save patch tests, since one swaps the process-wide Debug.DebugManager.</summary>
[CollectionDefinition(nameof(SaveOutputPatchesCollection), DisableParallelization = true)]
public sealed class SaveOutputPatchesCollection { }
