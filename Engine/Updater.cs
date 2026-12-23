using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GlowForge.Engine;

// Updates straight from the GitHub releases of Codingchancer/glowforge.
//
// GlowForge asks GitHub's public API for the newest release (no account or token), and when its version is newer
// than this one it downloads that release's setup exe and runs it with --install, the same path a manual update
// takes: the setup closes this copy cleanly (fans back to the BIOS, lights off), copies itself to Program Files and
// starts the new version. Settings in glowforge.json stay.
//
// Safety, because the setup runs as administrator:
// - only an installed copy (Program Files, writable by administrators only) updates itself, and the download is
//   kept in its own folder there, so no other program can swap the file between the check and the start;
// - the file must come from this repository's own release downloads over HTTPS, have the name of a setup exe, and
//   match the size and SHA-256 that GitHub's API reports for that release file.
public static class Updater
{
    public const string Repo = "Codingchancer/glowforge";
    const string Api = "https://api.github.com/repos/" + Repo + "/releases/latest";
    const string DownloadPrefix = "https://github.com/" + Repo + "/releases/download/";
    static readonly Regex SetupName = new(@"^GlowForge-Setup-[0-9][0-9.]*\.exe$", RegexOptions.IgnoreCase);

    public sealed record Release(Version Version, string Tag, string Name, string Url, long Size, string Sha256, string Notes);

    static readonly HttpClient http = MakeClient();
    static HttpClient MakeClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("GlowForge-updater");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    // this build's version, e.g. 2026.12.21.5 (builds from source say 1.0.0)
    public static Version Current
    {
        get
        {
            var v = typeof(Updater).Assembly.GetName().Version ?? new Version(0, 0);
            return Normalize(v);
        }
    }

    // 2026.12.21 and 2026.12.21.0 are the same version
    static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));

    // Only an installed copy updates itself: a build in bin\ or a portable folder would be replaced by an install
    // somewhere else, and its folder isn't protected from other programs.
    public static bool CanUpdate => UI.Installer.RunningInstalled && FanService.IsAdmin && UI.Installer.IsSingleFile;

    static string Folder => Path.Combine(UI.Installer.Dir, "update");

    // The newest release, or null if there is none or it can't be used. Throws on network errors.
    public static async Task<Release> Latest()
    {
        using var r = await http.GetAsync(Api);
        if (r.StatusCode == HttpStatusCode.NotFound) return null;   // no release yet
        r.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        if (root.TryGetProperty("draft", out var d) && d.GetBoolean()) return null;
        if (root.TryGetProperty("prerelease", out var p) && p.GetBoolean()) return null;
        string tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var ver)) return null;
        string notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
        foreach (var a in root.GetProperty("assets").EnumerateArray())
        {
            string name = a.GetProperty("name").GetString() ?? "";
            string url = a.GetProperty("browser_download_url").GetString() ?? "";
            if (!SetupName.IsMatch(name) || !url.StartsWith(DownloadPrefix, StringComparison.Ordinal)) continue;
            string digest = a.TryGetProperty("digest", out var dg) && dg.ValueKind == JsonValueKind.String ? dg.GetString() : null;
            if (digest == null || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) continue;   // nothing to check it against
            return new Release(Normalize(ver), tag, name, url, a.GetProperty("size").GetInt64(), digest[7..].ToLowerInvariant(), notes);
        }
        return null;
    }

    public static bool IsNewer(Release r) => r != null && r.Version > Current;

    // ---- when a download fails ----

    // GitHub busy, the connection dropped or a broken file: worth another try. A file that's gone (404) or a program
    // error isn't.
    public static bool IsTemporary(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: { } s } => (int)s >= 500 || s is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests,
        HttpRequestException or TaskCanceledException => true,
        IOException => ex is not (DirectoryNotFoundException or FileNotFoundException or PathTooLongException),
        _ => false,
    };

    // The same in words for the user; the log keeps the original message.
    public static string Explain(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: { } s } when (int)s >= 500 || s == HttpStatusCode.TooManyRequests => "GitHub is busy right now.",
        HttpRequestException { StatusCode: HttpStatusCode.NotFound } => "The file isn't on GitHub any more.",
        HttpRequestException { StatusCode: null } => "GitHub can't be reached. Is the internet connection working?",
        TaskCanceledException => "GitHub didn't answer in time.",
        _ => ex.Message,
    };

    // A failed download is tried again by itself after these waits, about 10 minutes in all.
    public sealed class Retry
    {
        static readonly int[] WaitSeconds = { 30, 120, 420 };
        public Release Release { get; private set; }   // null = nothing waits
        long at;
        int failed;

        // Returns false when it isn't worth trying again: tell the user.
        public bool Failed(Release r, Exception ex, long now)
        {
            if (!IsTemporary(ex) || failed >= WaitSeconds.Length) { Clear(); return false; }
            Release = r;
            at = now + WaitSeconds[failed++] * 1000L;
            return true;
        }
        public bool Due(long now) => Release != null && now >= at;
        public void Clear() { Release = null; failed = 0; }
    }

    static readonly TimeSpan StallTime = TimeSpan.FromSeconds(60);

    // HttpClient's timeout ends once the headers are in, so a connection that goes quiet would be waited on forever
    // (and no update would be looked for again): give up when nothing arrives for `stall`.
    public static async Task Copy(Stream from, Stream to, TimeSpan stall)
    {
        var buf = new byte[81920];
        using var quiet = new CancellationTokenSource();
        while (true)
        {
            quiet.CancelAfter(stall);
            int n;
            try { n = await from.ReadAsync(buf, quiet.Token); }
            catch (OperationCanceledException) { throw new IOException("The download stopped: GitHub sent nothing for a while."); }
            if (n == 0) return;
            await to.WriteAsync(buf.AsMemory(0, n));
        }
    }

    // Downloads the release's setup into the protected update folder and checks it. Returns the file, or throws.
    public static async Task<string> Download(Release r)
    {
        if (!CanUpdate) throw new InvalidOperationException("Only an installed copy running as administrator can update itself.");
        Directory.CreateDirectory(Folder);
        string file = Path.Combine(Folder, r.Name);
        string part = file + ".part";
        using (var resp = await http.GetAsync(r.Url, HttpCompletionOption.ResponseHeadersRead))
        {
            resp.EnsureSuccessStatusCode();
            // GitHub sends release files from its own download host; anything else isn't the file GitHub listed
            var host = resp.RequestMessage?.RequestUri?.Host ?? "";
            if (resp.RequestMessage?.RequestUri?.Scheme != "https"
                || !(host == "github.com" || host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase)))
                throw new IOException("The download was sent from " + host + ", not GitHub.");
            using var fs = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None);
            using var body = await resp.Content.ReadAsStreamAsync();
            await Copy(body, fs, StallTime);
        }
        var info = new FileInfo(part);
        if (info.Length != r.Size) { Clean(); throw new IOException($"The download has {info.Length} bytes, GitHub lists {r.Size}."); }
        string sha;
        using (var fs = File.OpenRead(part)) sha = Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
        if (sha != r.Sha256) { Clean(); throw new IOException("The download doesn't match the checksum GitHub lists for it."); }
        File.Move(part, file, true);
        return file;
    }

    // Runs the downloaded setup. It closes this copy (fans back to the BIOS), installs and starts the new version.
    public static void Install(string file)
    {
        DevLog.Write($"update: installing {Path.GetFileName(file)} over {Current}");
        // keep "start with Windows" as it is; PawnIO is already there or was declined before
        string args = "--install" + (UI.Startup.IsOn ? " --autostart" : "");
        Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = false, WorkingDirectory = Folder });
    }

    // Removes an old download (at start, once the new version runs).
    public static void Clean()
    {
        try
        {
            if (!CanUpdate || !Directory.Exists(Folder)) return;
            if (Environment.ProcessPath != null && Environment.ProcessPath.StartsWith(Folder, StringComparison.OrdinalIgnoreCase)) return;
            Directory.Delete(Folder, true);
        }
        catch { }
    }
}
