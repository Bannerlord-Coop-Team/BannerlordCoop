using Common.Logging;
using Common.Voice;

namespace GameInterface.Configuration;

public sealed class VoiceConfigData
{
    [ManagedConfigOption(Label = "Map full volume distance", AvailableSince = "0.1.6", Min = 0)]
    public float MapFullVolumeDistance { get; set; } = 5;

    [ManagedConfigOption(Label = "Map maximum voice distance",
        AvailableSince = "0.1.6", Min = 0, GreaterThan = nameof(MapFullVolumeDistance))]
    public float MapMaximumDistance { get; set; } = 20;

    [ManagedConfigOption(Label = "Scene full volume distance", AvailableSince = "0.1.6", Min = 0)]
    public float SceneFullVolumeDistance { get; set; } = 10;

    [ManagedConfigOption(Label = "Scene maximum voice distance",
        AvailableSince = "0.1.6", Min = 0, GreaterThan = nameof(SceneFullVolumeDistance))]
    public float SceneMaximumDistance { get; set; } = 50;

    public VoiceRanges ToRanges()
    {
        var ranges = new VoiceRanges(MapFullVolumeDistance, MapMaximumDistance,
            SceneFullVolumeDistance, SceneMaximumDistance);
        if (ranges.IsValid) return ranges;
        LogManager.GetLogger<VoiceConfigData>().Warning("Invalid voice distances in mod-config.json; using defaults");
        return new VoiceRanges();
    }
}
