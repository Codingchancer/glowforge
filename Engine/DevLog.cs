namespace GlowForge.Engine;

// devices.log next to the exe: device scans and failures with the time, so a device that drops out later
// (like the GPU's RGB chip) can be traced. Kept under ~200 KB: the older half is cut off.
public static class DevLog
{
    static readonly object l = new();
    static string FilePath => Path.Combine(AppContext.BaseDirectory, "devices.log");

    public static void Write(string msg)
    {
        lock (l)
        {
            try
            {
                var f = new FileInfo(FilePath);
                if (f.Exists && f.Length > 200_000)
                {
                    var lines = File.ReadAllLines(FilePath);
                    File.WriteAllLines(FilePath, lines.Skip(lines.Length / 2));
                }
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{Environment.ProcessId}] {msg}\n");
            }
            catch { }
        }
    }
}
