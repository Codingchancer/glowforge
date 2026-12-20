using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GlowForge.Engine;

// What the API may do to the app. MainForm implements it and runs each call on the UI thread.
public interface IApiHost
{
    JsonObject State();
    string SetProfile(string name);        // null = done, else an error
    void SetBrightness(float percent);
    void SetPaused(bool paused);
    void NextProfile();
    JsonObject Fans();
    string SetFan(string fan, string mode, float? percent, string curve);   // null = done, else an error
}

// A small local HTTP API for scripts, Stream Deck buttons and the MCP bridge. Off by default; listens on
// localhost only and wants the token from glowforge.json in an "Authorization: Bearer" header, so web pages
// open in a browser can't use it (they can't send that header to another origin without a CORS preflight,
// which is never answered). Fans can be changed too (needs admin); a fixed speed still keeps the fan's minimum
// and goes to full speed when the CPU or GPU gets hot (FanService.FixedHotTemp).
public sealed class LocalApi : IDisposable
{
    public const int DefaultPort = 47330;
    readonly IApiHost host;
    readonly FanService fans;
    readonly string token;
    HttpListener http;
    public int Port { get; }
    public string Error { get; private set; }

    public LocalApi(IApiHost host, FanService fans, int port, string token)
    {
        this.host = host;
        this.fans = fans;
        this.token = token;
        Port = port;
    }

    public bool Start()
    {
        try
        {
            http = new HttpListener();
            http.Prefixes.Add($"http://localhost:{Port}/");   // "localhost" needs no URL reservation or admin
            http.Start();
            _ = Loop();
            return true;
        }
        catch (Exception ex) { Error = ex.Message; http = null; return false; }
    }

    async Task Loop()
    {
        while (http is { IsListening: true })
        {
            HttpListenerContext c;
            try { c = await http.GetContextAsync(); } catch { return; }
            _ = Task.Run(() => Handle(c));
        }
    }

    void Handle(HttpListenerContext c)
    {
        int code = 200;
        JsonNode body;
        try { (code, body) = Route(c.Request); }
        catch (Exception ex) { code = 500; body = new JsonObject { ["error"] = ex.Message }; }
        try
        {
            var bytes = Encoding.UTF8.GetBytes(body?.ToJsonString(Json) ?? "{}");
            c.Response.StatusCode = code;
            c.Response.ContentType = "application/json; charset=utf-8";
            c.Response.ContentLength64 = bytes.Length;
            c.Response.OutputStream.Write(bytes);
            c.Response.Close();
        }
        catch { }
    }

    (int, JsonNode) Route(HttpListenerRequest r)
    {
        // a browser page sends Origin; scripts and the MCP bridge don't. Refuse browsers outright.
        if (r.Headers["Origin"] != null) return (403, Err("Requests from web pages aren't allowed."));
        if (r.Headers["Authorization"] != "Bearer " + token) return (401, Err("Send the token from glowforge.json (ApiToken) as \"Authorization: Bearer <token>\"."));
        string path = r.Url!.AbsolutePath.TrimEnd('/').ToLowerInvariant(), m = r.HttpMethod;
        JsonObject arg = null;
        if (m == "POST" && r.HasEntityBody)
        {
            using var sr = new StreamReader(r.InputStream, Encoding.UTF8);
            var text = sr.ReadToEnd();
            arg = text.Length == 0 ? new JsonObject() : JsonNode.Parse(text) as JsonObject;
            if (arg == null) return (400, Err("The body must be a JSON object."));
        }
        arg ??= new JsonObject();
        switch (m, path)
        {
            case ("GET", "/api/v1" or "/api/v1/state"): return (200, host.State());
            case ("GET", "/api/v1/sensors"):
            {
                // without admin, sensors are only read while someone looks: ask for a minute of readings, wait for the first
                Interlocked.Exchange(ref fans.WatchUntil, Environment.TickCount64 + 60000);
                for (int i = 0; i < 30 && fans.Sensors.Length == 0; i++) Thread.Sleep(100);
                var a = new JsonArray();
                foreach (var s in fans.Sensors) a.Add(new JsonObject { ["key"] = s.Key, ["group"] = s.Group, ["name"] = s.Name, ["type"] = s.Type, ["value"] = Math.Round(s.Value, 2) });
                if (a.Count == 0) foreach (var t in fans.Temps) a.Add(new JsonObject { ["key"] = t.Key, ["name"] = t.Name, ["type"] = "Temperature", ["value"] = Math.Round(t.Value, 1) });
                return (200, new JsonObject { ["sensors"] = a });
            }
            case ("GET", "/api/v1/fans"): return (200, host.Fans());
            case ("POST", "/api/v1/fan"):
            {
                var fan = arg["fan"] is JsonValue fv && fv.TryGetValue(out string fs) ? fs : null;
                var mode = arg["mode"] is JsonValue mv && mv.TryGetValue(out string ms) ? ms : null;
                float? pct = arg["percent"] is JsonValue pv && pv.TryGetValue(out double pd) ? (float)pd : null;
                var curve = arg["curve"] is JsonValue cv && cv.TryGetValue(out string cs) ? cs : null;
                if (string.IsNullOrWhiteSpace(fan) || string.IsNullOrWhiteSpace(mode))
                    return (400, Err("Give the fan and a mode: {\"fan\": \"CPU Fan\", \"mode\": \"fixed\", \"percent\": 60}. Modes: fixed, curve, shared (with \"curve\"), bios."));
                var e = host.SetFan(fan, mode, pct, curve);
                if (e != null) return (400, Err(e));
                Thread.Sleep(2500);   // the fan service applies it on its next tick: answer with the new speed
                return (200, host.Fans());
            }
            case ("POST", "/api/v1/profile"):
            {
                var name = arg["name"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(name)) return (400, Err("Give the profile's name: {\"name\": \"Fire\"}."));
                var e = host.SetProfile(name);
                return e == null ? (200, host.State()) : (404, Err(e));
            }
            case ("POST", "/api/v1/profile/next"): host.NextProfile(); return (200, host.State());
            case ("POST", "/api/v1/brightness"):
            {
                if (arg["value"] is not JsonValue v || !v.TryGetValue(out double d)) return (400, Err("Give a value from 0 to 100: {\"value\": 50}."));
                host.SetBrightness((float)Math.Clamp(d, 0, 100));
                return (200, host.State());
            }
            case ("POST", "/api/v1/pause"):
            {
                bool p = arg["paused"] is JsonValue v && v.TryGetValue(out bool b) ? b : true;
                host.SetPaused(p);
                return (200, host.State());
            }
        }
        return (404, Err($"No {m} {path}. Try GET /api/v1/state, /api/v1/sensors, /api/v1/fans; POST /api/v1/fan, /api/v1/profile, /api/v1/profile/next, /api/v1/brightness, /api/v1/pause."));
    }

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    static JsonObject Err(string s) => new() { ["error"] = s };

    public void Dispose()
    {
        try { http?.Stop(); http?.Close(); } catch { }
        http = null;
    }

    public static string NewToken() => Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
}
