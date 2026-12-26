namespace GameInterface.Configuration;

/// <summary>The host's options as they are now, also after a console command changed them.</summary>
internal interface ILiveModOptions
{
    ModOptions Current { get; }
}

/// <inheritdoc cref="ILiveModOptions"/>
internal sealed class LiveModOptions : ILiveModOptions
{
    public ModOptions Current => ModConfigProvider.ModOptions;
}
