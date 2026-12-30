#if DEBUG
using Common;
using System.Collections.Generic;
using System.Threading;
using static TaleWorlds.Library.CommandLineFunctionality;

namespace GameInterface.Services.GameDebug.Commands;

/// <summary>
/// Turns the DEBUG character creation skip off, so a live test can drive the real join flow,
/// including the starting options window the skip also bypasses.
/// </summary>
public static class CharacterCreationDebugCommands
{
    private static int skipDisabled;

    /// <summary>Whether DEBUG joins skip character creation and the starting options window.</summary>
    public static bool SkipEnabled => Volatile.Read(ref skipDisabled) == 0;

    // Attributed like report_build, so it can be set on a client before it joins and outlives the session.
    [CommandLineArgumentFunction("skip", "coop.debug.character_creation")]
    public static string Skip(List<string> args)
    {
        if (args.Count != 1 || (args[0] != "on" && args[0] != "off"))
        {
            return "Usage: coop.debug.character_creation.skip <on|off>";
        }
        if (ModInformation.IsServer)
        {
            return "skip must be run on a client.";
        }

        Volatile.Write(ref skipDisabled, args[0] == "off" ? 1 : 0);
        return $"Character creation skip is {(SkipEnabled ? "on" : "off")}.";
    }
}
#endif
