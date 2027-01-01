using TaleWorlds.MountAndBlade.Source.Missions.Handlers;

namespace E2E.Tests.Services.Locations;

/// <summary>Board-game handler fake that records whether the game uninstalled it.</summary>
internal sealed class RecordingBoardGameHandler : IBoardGameHandler
{
    public bool Uninstalled { get; private set; }

    void IBoardGameHandler.SwitchTurns()
    {
    }

    void IBoardGameHandler.DiceRoll(int roll)
    {
    }

    void IBoardGameHandler.Install()
    {
    }

    void IBoardGameHandler.Uninstall() => Uninstalled = true;

    void IBoardGameHandler.Activate()
    {
    }
}
