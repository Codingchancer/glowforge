namespace GlowForge.Engine;

// An error nobody catches on a background thread ends the whole program. For a thread that has to keep going, this
// writes the error down and starts its loop again: what went wrong is skipped, GlowForge stays on.
public static class Survive
{
    const int LogEveryMs = 60000, LongestPauseMs = 1000;

    // Runs `loop` until it returns by itself or `running` says to stop. `failed` puts things right before the next try.
    public static void Run(string name, Func<bool> running, Action loop, Action failed = null)
    {
        long nextLog = 0, lastFail = 0;
        int pause = 0, unlogged = 0;
        while (running())
        {
            try { loop(); return; }
            catch (Exception ex)
            {
                long now = Environment.TickCount64;
                // the same error on every frame may not fill the log or keep a core busy: wait longer each time
                pause = now - lastFail > 5000 ? 15 : Math.Min(pause * 2, LongestPauseMs);
                if (now >= nextLog)
                {
                    DevLog.Append("crash.log", $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} ({name}: skipped, GlowForge goes on{(unlogged > 0 ? $"; {unlogged} more since the last entry" : "")})\n{ex}\n\n");
                    nextLog = now + LogEveryMs;
                    unlogged = 0;
                }
                else unlogged++;
                failed?.Invoke();
                Thread.Sleep(pause);
                lastFail = Environment.TickCount64;
            }
        }
    }
}
