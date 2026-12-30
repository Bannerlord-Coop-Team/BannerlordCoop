namespace Coop.Api;

/// <summary>Co-op's chat box.</summary>
public interface ICoopChat
{
    /// <summary>
    /// True while this player is typing in the chat box, so a mod's hotkeys can ignore the keys. Always false on the
    /// server.
    /// </summary>
    bool IsTyping { get; }
}
