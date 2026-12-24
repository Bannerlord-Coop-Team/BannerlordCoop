using GameInterface.CoopSessionData.Save.Data;
using GameInterface.Services;
using GameInterface.Services.Players.Data;

namespace GameInterface.CoopSessionData;

public interface ICoopSessionProvider : IGameAbstraction
{
    ICoopSession CoopSession { get; set; }

    /// <summary>Loaded rows awaiting registration, or null outside the load window.</summary>
    Player[] PendingPlayerRegistrations { get; set; }
}

public class CoopSessionProvider : ICoopSessionProvider
{
    public ICoopSession CoopSession { get; set; } = Save.Data.CoopSession.Empty;
    public Player[] PendingPlayerRegistrations { get; set; }
}
