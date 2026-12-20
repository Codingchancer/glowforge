using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace GlowForge.Engine;

// Frame pacing with a high-resolution waitable timer: accurate to well under a millisecond without
// timeBeginPeriod, which raises the timer rate for the process and which Windows 11 ignores for hidden windows.
public sealed class FrameClock : IDisposable
{
    readonly AutoResetEvent wake = new(false);
    readonly EventWaitHandle timer;      // null = Windows has no high-resolution timer, plain waits are used
    long next;                           // when the next frame is due (Stopwatch ticks)

    public FrameClock()
    {
        IntPtr h = CreateWaitableTimerExW(IntPtr.Zero, null, 2 /* high resolution */, 0x1F0003);
        if (h == IntPtr.Zero) return;
        timer = new EventWaitHandle(false, EventResetMode.AutoReset);
        timer.SafeWaitHandle.Dispose();
        timer.SafeWaitHandle = new SafeWaitHandle(h, true);
    }

    // Ends an Idle() wait at once. Safe from any thread, and after Dispose.
    public void Wake() { try { wake.Set(); } catch (ObjectDisposedException) { } }

    // Waits until the next frame is due. Deadlines are absolute, so small delays don't add up;
    // after a long stall it starts afresh instead of rushing out frames to catch up.
    public void Frame(double period)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp(), step = (long)(period * System.Diagnostics.Stopwatch.Frequency);
        next += step;
        if (next > now + step) next = now + step;
        if (next <= now) { if (next < now - step) next = now; return; }
        double ms = (next - now) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        long due = -(long)(ms * 10000);   // negative = relative, in 100 ns units
        if (timer != null && SetWaitableTimer(timer.SafeWaitHandle, ref due, 0, IntPtr.Zero, IntPtr.Zero, false)) timer.WaitOne(1000);
        else Thread.Sleep(Math.Max(1, (int)ms));
    }

    // Nothing is moving: sleep until something changes, or at most maxMs.
    public void Idle(int maxMs)
    {
        wake.WaitOne(maxMs);
        next = System.Diagnostics.Stopwatch.GetTimestamp();
    }

    public void Dispose() { timer?.Dispose(); wake.Dispose(); }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWaitableTimerExW(IntPtr attr, string name, uint flags, uint access);
    [DllImport("kernel32.dll")] static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long due, int period, IntPtr fn, IntPtr arg, bool resume);
}
