using System.Net.Http;
using System.Text;
using System.Text.Json;
using GlowForge.Engine;

namespace GlowForge.Drivers;

// Razer devices through the Razer Chroma SDK's local REST service (installed with Razer Synapse, port 54235).
// The SDK doesn't say which Razer devices are plugged in, so the user ticks the kinds they own in
// Settings › Razer Chroma; each becomes a device with the SDK's grid (keyboard 6x22, mouse 9x7, ...).
// A session must hear from us at least every 15 s (heartbeat), and ends with DELETE when GlowForge closes.
public sealed class ChromaDriver : IRgbDriver
{
    public string Name => "Razer Chroma";
    public bool AlwaysSend => true;
    const string Sdk = "http://localhost:54235/razer/chromasdk";

    // SDK device kind, its custom effect, rows x columns, GlowForge device type, display name
    public static readonly (string Kind, string Effect, int Rows, int Cols, int Type, string Name)[] Kinds =
    {
        ("keyboard", "CHROMA_CUSTOM", 6, 22, 5, "Razer keyboard"),
        ("mouse", "CHROMA_CUSTOM2", 9, 7, 6, "Razer mouse"),
        ("mousepad", "CHROMA_CUSTOM", 1, 15, 7, "Razer mouse pad"),
        ("headset", "CHROMA_CUSTOM", 1, 5, 8, "Razer headset"),
        ("keypad", "CHROMA_CUSTOM", 4, 5, 18, "Razer keypad"),
        ("chromalink", "CHROMA_CUSTOM", 1, 5, 17, "Razer Chroma Link"),
    };

    static readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(2) };
    string uri;
    readonly Dictionary<RgbDevice, (string Kind, string Effect, int Rows, int Cols, uint[] Last)> devs = new();
    double nextBeat, nextSend;

    // Razer-made products that Synapse lights through Chroma Link (cases and other "Chroma Link" products get the
    // SDK's 5 virtual LEDs; the first is the colour of the whole product). USB product id, kind, name.
    static readonly (ushort Pid, string Kind, string Name)[] AutoProducts =
    {
        (0x0F13, "chromalink", "Lian Li O11 Dynamic Razer Edition"),
    };

    // kinds switched on by themselves because such a product is plugged in and the user hasn't set them in
    // Settings (shown ticked there); with the product's name
    public static volatile string[] AutoKinds = Array.Empty<string>();
    static readonly Dictionary<string, string> autoNames = new();

    static List<(string Kind, string Name)> Plugged()
    {
        try
        {
            var pids = HidDevice.Enumerate(0x1532).Select(h => h.Pid).ToHashSet();
            pids.ExceptWith(RazerHidDriver.ActivePids);   // driven over USB already: no Synapse session for it
            return AutoProducts.Where(p => pids.Contains(p.Pid)).Select(p => (p.Kind, p.Name)).ToList();
        }
        catch { return new(); }
    }

    public List<RgbDevice> Detect(AppConfig cfg)
    {
        var list = new List<RgbDevice>();
        var plugged = Plugged();   // one look at the USB devices per scan
        var auto = cfg.ChromaAuto ? plugged.Where(p => !cfg.Chroma.Contains(p.Kind)).ToList() : new();
        AutoKinds = auto.Select(a => a.Kind).ToArray();
        lock (autoNames) { autoNames.Clear(); foreach (var a in plugged) autoNames[a.Kind] = a.Name; }
        var want = Kinds.Where(k => cfg.Chroma.Contains(k.Kind) || AutoKinds.Contains(k.Kind)).ToList();
        if (want.Count == 0) return list;
        foreach (var a in auto) DevLog.Write($"Razer Chroma: {a.Name} is plugged in, lighting it through Razer Synapse");
        try
        {
            var info = new
            {
                title = "GlowForge",
                description = "Free RGB lighting",
                author = new { name = "GlowForge", contact = "local" },
                device_supported = want.Select(k => k.Kind).ToArray(),
                category = "application",
            };
            using var r = http.PostAsync(Sdk, new StringContent(JsonSerializer.Serialize(info), Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
            using var doc = JsonDocument.Parse(r.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            uri = doc.RootElement.GetProperty("uri").GetString();
        }
        catch (Exception ex) { DevLog.Write("Razer Chroma: SDK not running (is Razer Synapse installed?): " + ex.Message); return list; }
        Thread.Sleep(1500);   // the session's endpoints need a moment before they answer

        foreach (var k in want)
        {
            string named;
            lock (autoNames) autoNames.TryGetValue(k.Kind, out named);
            var d = new RgbDevice { Type = k.Type, Name = (named ?? k.Name) + " (Chroma)", ShortName = named ?? k.Name, Vendor = "Razer", Location = "chroma:" + k.Kind, Port = "Chroma SDK", Driver = this };
            int n = k.Rows * k.Cols;
            var matrix = new uint[n];
            for (int i = 0; i < n; i++) matrix[i] = (uint)i;
            d.Zones.Add(k.Rows > 1 ? new Zone { Name = k.Name, Type = 2, Count = n, MatrixW = k.Cols, MatrixH = k.Rows, Matrix = matrix } : new Zone { Name = k.Name, Type = 1, Count = n });
            for (int i = 0; i < n; i++) d.LedNames.Add(k.Rows > 1 ? $"Row {i / k.Cols + 1} column {i % k.Cols + 1}" : $"LED {i + 1}");
            d.PreferredSize = k.Kind switch { "keyboard" => new SizeF(110, 30), "mouse" => new SizeF(14, 18), "keypad" => new SizeF(24, 20), _ => new SizeF(40, 6) };
            d.Finish();
            lock (devs) devs[d] = (k.Kind, k.Effect, k.Rows, k.Cols, null);
            list.Add(d);
        }
        DevLog.Write($"Razer Chroma: session open, {list.Count} device kind(s)");
        return list;
    }

    public bool Send(RgbDevice d, uint[] colors)
    {
        if (uri == null) return false;
        (string Kind, string Effect, int Rows, int Cols, uint[] Last) s;
        lock (devs) if (!devs.TryGetValue(d, out s)) return false;
        double now = DriverHelp.NowMs();
        if (now >= nextBeat)
        {
            nextBeat = now + 5000;
            try { http.PutAsync(uri + "/heartbeat", null).GetAwaiter().GetResult().Dispose(); } catch { }
        }
        if (s.Last != null && colors.AsSpan().SequenceEqual(s.Last)) return false;
        if (now < nextSend) return false;   // ~30 updates a second is all the SDK keeps up with
        // Chroma colours are 0x00BBGGRR, the same packing GlowForge uses
        object param = s.Rows > 1
            ? Enumerable.Range(0, s.Rows).Select(r => colors.Skip(r * s.Cols).Take(s.Cols).ToArray()).ToArray()
            : colors.Take(s.Cols).ToArray();
        string body = JsonSerializer.Serialize(new { effect = s.Effect, param });
        try
        {
            using var r = http.PutAsync($"{uri}/{s.Kind}", new StringContent(body, Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
            if (!r.IsSuccessStatusCode) throw new IOException("Chroma SDK said " + (int)r.StatusCode);
        }
        catch (HttpRequestException ex) { throw new IOException("Chroma SDK stopped answering", ex); }
        catch (TaskCanceledException ex) { throw new IOException("Chroma SDK stopped answering", ex); }
        lock (devs) devs[d] = (s.Kind, s.Effect, s.Rows, s.Cols, (uint[])colors.Clone());
        return true;
    }

    public void Flush() => nextSend = DriverHelp.NowMs() + 32;

    public void Close()
    {
        lock (devs) devs.Clear();
        if (uri == null) return;
        try { http.DeleteAsync(uri).GetAwaiter().GetResult().Dispose(); } catch { }   // hands the lights back to Synapse
        uri = null;
    }
}
