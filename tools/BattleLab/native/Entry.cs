using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace BattleLab;

/// <summary>Start one private engine and record its final status before process shutdown.</summary>
public class Entry : MBSubModuleBase
{
    // Managed shutdown blocks on the native mission thread. Both peers flush their traces first.
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool TerminateProcess(IntPtr process, uint exitCode);
    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "_exit")]
    private static extern void ExitLinux(int exitCode);

    private bool started;
    private readonly System.Diagnostics.Stopwatch boot = System.Diagnostics.Stopwatch.StartNew();
    public static void Finish(Exception failure)
    {
        bool success = failure == null;
        if (!success) Console.WriteLine(failure);
        var result = new
        {
            runId = System.Environment.GetEnvironmentVariable("BATTLE_RUN_ID"),
            role = System.Environment.GetEnvironmentVariable("BATTLE_ROLE"),
            completed = success,
            error = failure?.Message
        };
        var directory = System.Environment.GetEnvironmentVariable("BATTLE_RESULTS");
        File.WriteAllText(Path.Combine(directory, "result.json"), Newtonsoft.Json.JsonConvert.SerializeObject(result));
        Console.WriteLine(success ? "SANDBOX_COMPLETE" : "SANDBOX_FAIL");
        int code = success ? 0 : 1;
        if (OperatingSystem.IsWindows())
            TerminateProcess(System.Diagnostics.Process.GetCurrentProcess().Handle, (uint)code);
        else
            ExitLinux(code);
    }

    protected override void OnSubModuleLoad()
    {
        base.OnSubModuleLoad();
        Console.SetOut(new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });
        if (OperatingSystem.IsLinux()) Console.SetError(Console.Out);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Console.WriteLine(e.ExceptionObject);
        Console.WriteLine("BattleLab loaded");
    }

    protected override void OnApplicationTick(float dt)
    {
        if (started || GameStateManager.Current == null || boot.Elapsed.TotalSeconds < 5) return;
        TaleWorlds.MountAndBlade.FaceGen.CreateInstance();
        if (!TaleWorlds.Core.FaceGen.GetRaceNames().Contains("human")) return;
        started = true;
        MBGameManager.StartNewGame(new BattleLabGame());
    }
}

/// <summary>Open the requested scene with the scripted battle mission.</summary>
internal class BattleLabGame : EditorGameManager
{
    public override void OnLoadFinished()
    {
        base.OnLoadFinished();
        MBCommon.CurrentGameType = MBCommon.GameType.Single;
        GameNetwork.InitializeCompressionInfos();
        GameNetwork.Initialize(new GameNetworkHandler());
        var sceneName = System.Environment.GetEnvironmentVariable("BATTLE_SCENE");
        Console.WriteLine($"Opening {sceneName}");
        var scene = new MissionInitializerRecord(sceneName) { DoNotUseLoadingScreen = true };
        MissionState.OpenNew("BattleLab", scene, _ => new MissionBehavior[] { new BattleMission() });
    }
}
