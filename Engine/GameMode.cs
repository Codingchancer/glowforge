using System.Runtime.InteropServices;

namespace GlowForge.Engine;

// Keeps GlowForge out of a game's way.
//
// Windows QoS: a thread marked EcoQoS runs on efficiency cores at low clocks; HighQoS asks for full speed. Windows
// guesses on its own (a minimised window counts as background work), so the engine says it outright: render and
// sender threads are High while colours are changing and Eco while they stand still; fan, sensor and helper
// threads are always Eco. Normal process priority and no MMCSS: a lighting app must never outrank the game.
//
// Game mode: while a full-screen app is in front, the slow buses that can make a game stutter are left alone:
// the GPU's RGB chip (NVAPI I2C) holds its last colour and the sensors are read less often.
public static class GameMode
{
    // true while a full-screen game or video is in front and game mode is on in Settings
    public static volatile bool Active;
    static long nextCheck;

    // Cheap (a few window calls); the engine calls it every frame and it really checks once a second.
    public static void Update(AppConfig cfg)
    {
        long now = Environment.TickCount64;
        if (now < nextCheck) return;
        nextCheck = now + 1000;
        bool on = false;
        if (cfg.GameMode)
        {
            try { on = Automation.FullscreenInFront() && !OwnWindowInFront(); } catch { on = false; }
        }
        if (on != Active) DevLog.Write(on ? "game mode on: GPU lights held, sensors read every 2 s" : "game mode off");
        Active = on;
    }

    static bool OwnWindowInFront()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
        return pid == (uint)Environment.ProcessId;
    }

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
}

public static class Qos
{
    // per thread: Eco = efficiency mode, High = full speed, Default = let Windows decide
    public enum Level { Default, Eco, High }

    [ThreadStatic] static Level current;

    public static void Set(Level level)
    {
        if (current == level) return;
        current = level;
        try
        {
            var s = new PowerThrottlingState
            {
                Version = 1,
                ControlMask = level == Level.Default ? 0u : ExecutionSpeed,
                StateMask = level == Level.Eco ? ExecutionSpeed : 0u,
            };
            SetThreadInformation(GetCurrentThread(), ThreadPowerThrottling, ref s, (uint)Marshal.SizeOf<PowerThrottlingState>());
        }
        catch { }   // older Windows: no thread QoS, nothing to do
    }

    const int ThreadPowerThrottling = 3;
    const uint ExecutionSpeed = 1;

    [StructLayout(LayoutKind.Sequential)]
    struct PowerThrottlingState { public uint Version, ControlMask, StateMask; }

    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();
    [DllImport("kernel32.dll")] static extern bool SetThreadInformation(IntPtr thread, int cls, ref PowerThrottlingState info, uint size);
}
