using GlowForge.Engine;

namespace GlowForge.Drivers;

// A built-in device driver. Detect() runs on a background thread; Send() on the light engine thread.
public interface IRgbDriver
{
    string Name { get; }
    List<RgbDevice> Detect(AppConfig cfg);
    // Returns true if anything was written (or queued for Flush), false if the driver skipped this frame. Without
    // AlwaysSend, false means the device doesn't show these colours yet: the engine offers them again.
    // Throws IOException when the device didn't accept the data, so the engine can notice a dead device.
    // `colors` is reused for the next frame after Send returns: copy what must be kept.
    bool Send(RgbDevice d, uint[] colors);
    // true = Send is called every frame (the driver throttles and tracks changes itself)
    bool AlwaysSend => false;
    // called after Send for all of a driver's devices in one frame; throws IOException on failure
    void Flush() { }
    // before sleep or exit: a driver that queues its writes sends what's still waiting, for at most `ms`
    void Drain(int ms) { }
    // before the last frame (exit, sleep): the next Send goes out at once, past the driver's own pacing and game mode
    void ResetThrottle() { }
    void Close();
}

public static class DriverHelp
{
    public static void Sleep(int ms) => Thread.Sleep(ms);

    // Milliseconds from a high-resolution clock. Environment.TickCount64 only moves in ~15.6 ms steps on Windows,
    // so a "send again after 16 ms" check with it lets through every second 60 FPS frame only (~30 FPS).
    public static double NowMs() => System.Diagnostics.Stopwatch.GetTimestamp() * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

    // Waits a short, exact time. Thread.Sleep(1) lasts up to ~15.6 ms on Windows (GlowForge doesn't raise the
    // timer rate), so the wait uses a high-resolution waitable timer (one per thread, like FrameClock) and spins
    // only the last half millisecond, so it costs next to no CPU.
    [ThreadStatic] static System.Threading.EventWaitHandle timer;
    [ThreadStatic] static bool noTimer;

    public static void Wait(double ms)
    {
        if (ms <= 0) return;
        double until = NowMs() + ms;
        if (ms > 1 && !noTimer)
        {
            if (timer == null)
            {
                IntPtr h = CreateWaitableTimerExW(IntPtr.Zero, null, 2 /* high resolution */, 0x1F0003);
                if (h == IntPtr.Zero) noTimer = true;
                else
                {
                    timer = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset);
                    timer.SafeWaitHandle.Dispose();
                    timer.SafeWaitHandle = new Microsoft.Win32.SafeHandles.SafeWaitHandle(h, true);
                }
            }
            long due = -(long)((ms - 0.5) * 10000);   // negative = relative, in 100 ns units
            if (timer != null && SetWaitableTimer(timer.SafeWaitHandle, ref due, 0, IntPtr.Zero, IntPtr.Zero, false)) timer.WaitOne(1000);
        }
        else if (ms > 16) Thread.Sleep((int)ms - 16);
        var spin = new SpinWait();
        while (NowMs() < until) spin.SpinOnce(-1);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern IntPtr CreateWaitableTimerExW(IntPtr attr, string name, uint flags, uint access);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool SetWaitableTimer(Microsoft.Win32.SafeHandles.SafeWaitHandle timer, ref long due, int period, IntPtr fn, IntPtr arg, bool resume);

    public static byte R(uint c) => (byte)(c & 0xFF);
    public static byte G(uint c) => (byte)((c >> 8) & 0xFF);
    public static byte B(uint c) => (byte)((c >> 16) & 0xFF);
}
