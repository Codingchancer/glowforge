namespace GlowForge.Engine;

// devices.log next to the exe: device scans and failures with the time, so a device that drops out later
// (like the GPU's RGB chip) can be traced. Kept under ~200 KB: the older half is cut off.
public static class DevLog
{
    static readonly object l = new();

    public static void Write(string msg) => Append("devices.log", $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{Environment.ProcessId}] {msg}\n");

    // Adds to a log file next to the exe (devices.log, fans.log, crash.log) and keeps it under ~200 KB.
    public static void Append(string file, string text)
    {
        lock (l)
        {
            try
            {
                var path = Path.Combine(AppContext.BaseDirectory, file);
                var f = new FileInfo(path);
                if (f.Exists && f.Length > 200_000)
                {
                    var lines = File.ReadAllLines(path);
                    File.WriteAllLines(path, lines.Skip(lines.Length / 2));
                }
                File.AppendAllText(path, text);
            }
            catch { }
        }
    }
}
