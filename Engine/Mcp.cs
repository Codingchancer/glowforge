using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GlowForge.Engine;

// "GlowForge.exe --mcp": a Model Context Protocol server over stdio (one JSON-RPC message per line) that lets an
// AI assistant read sensors and switch lighting. It only talks to the running app's local API, with the token
// from glowforge.json, so it can do nothing the API can't.
public static class McpBridge
{
    static readonly (string Name, string Description, JsonObject Schema, string Method, string Path)[] Tools =
    {
        ("get_lighting_state", "The current lighting profile, all profile names, brightness, pause state and RGB devices.", Obj(), "GET", "/api/v1/state"),
        ("list_sensors", "All hardware sensor readings: temperatures, loads, clocks, fan speeds, power.", Obj(), "GET", "/api/v1/sensors"),
        ("list_fans", "Fans with their RPM, speed %, mode (BIOS, Fixed, Curve, Shared), what drives them now, and the shared curves there are.", Obj(), "GET", "/api/v1/fans"),
        ("set_fan", "Change how one fan is driven. fixed = a steady speed (percent); curve = the fan's own temperature curve; shared = a shared curve by name; bios = hand it back to the BIOS. Needs GlowForge running as administrator. A fixed speed never goes below the fan's safe minimum, and goes to 100% while the CPU or GPU is at 85 °C or more.",
            Req(new[] { "fan", "mode" }, ("fan", "string", "The fan's name or id, as list_fans gives it"), ("mode", "string", "fixed, curve, shared or bios"),
                ("percent", "number", "For fixed: speed from 0 to 100"), ("curve", "string", "For shared: the shared curve's name")), "POST", "/api/v1/fan"),
        ("set_profile", "Switch the lighting to a profile by name.", Obj(("name", "string", "The profile's name, as get_lighting_state lists it")), "POST", "/api/v1/profile"),
        ("next_profile", "Switch to the next lighting profile.", Obj(), "POST", "/api/v1/profile/next"),
        ("set_brightness", "Set the lighting brightness.", Obj(("value", "number", "Brightness from 0 to 100")), "POST", "/api/v1/brightness"),
        ("pause_lighting", "Pause (lights off) or resume the lighting.", Obj(("paused", "boolean", "true to pause, false to resume")), "POST", "/api/v1/pause"),
    };

    static JsonObject Req(string[] required, params (string Name, string Type, string Desc)[] props)
    {
        var o = Obj(props);
        o["required"] = new JsonArray(required.Select(x => (JsonNode)x).ToArray());
        return o;
    }

    static JsonObject Obj(params (string Name, string Type, string Desc)[] props)
    {
        var p = new JsonObject();
        foreach (var (n, t, d) in props) p[n] = new JsonObject { ["type"] = t, ["description"] = d };
        var o = new JsonObject { ["type"] = "object", ["properties"] = p };
        if (props.Length > 0) o["required"] = new JsonArray(props.Select(x => (JsonNode)x.Name).ToArray());
        return o;
    }

    public static void Run()
    {
        var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        string line;
        while ((line = stdin.ReadLine()) != null)
        {
            if (line.Trim().Length == 0) continue;
            JsonObject msg;
            try { msg = JsonNode.Parse(line) as JsonObject; } catch { continue; }
            if (msg == null) continue;
            var id = msg["id"]?.DeepClone();
            if (id == null) continue;                            // a notification: nothing to answer
            JsonNode result = null, error = null;
            try { result = Answer(msg["method"]?.GetValue<string>(), msg["params"] as JsonObject, http); }
            catch (Exception ex) { error = new JsonObject { ["code"] = -32603, ["message"] = ex.Message }; }
            if (result == null && error == null) error = new JsonObject { ["code"] = -32601, ["message"] = "Unknown method" };
            var reply = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id };
            if (error != null) reply["error"] = error; else reply["result"] = result;
            stdout.WriteLine(reply.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        }
    }

    static JsonNode Answer(string method, JsonObject args, HttpClient http)
    {
        switch (method)
        {
            case "initialize":
                return new JsonObject
                {
                    ["protocolVersion"] = args?["protocolVersion"]?.GetValue<string>() ?? "2025-06-18",
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                    ["serverInfo"] = new JsonObject { ["name"] = "glowforge", ["version"] = "1.0" },
                    ["instructions"] = "Controls GlowForge, the PC's RGB lighting and fan app. Lighting and fans can be changed; sensors are read only. Check list_fans before and after changing a fan.",
                };
            case "ping": return new JsonObject();
            case "tools/list":
                var list = new JsonArray();
                foreach (var t in Tools) list.Add(new JsonObject { ["name"] = t.Name, ["description"] = t.Description, ["inputSchema"] = t.Schema.DeepClone() });
                return new JsonObject { ["tools"] = list };
            case "tools/call":
                var name = args?["name"]?.GetValue<string>();
                var tool = Tools.FirstOrDefault(t => t.Name == name);
                if (tool.Name == null) return Text($"No tool called {name}.", true);
                return Call(tool.Method, tool.Path, args?["arguments"] as JsonObject, http);
        }
        return null;
    }

    static JsonObject Call(string method, string path, JsonObject arguments, HttpClient http)
    {
        var (port, token, why) = ReadConfig();
        if (why != null) return Text(why, true);
        var req = new HttpRequestMessage(new HttpMethod(method), $"http://localhost:{port}{path}");
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
        if (method == "POST") req.Content = new StringContent((arguments ?? new JsonObject()).ToJsonString(), Encoding.UTF8, "application/json");
        try
        {
            var res = http.Send(req);
            var body = new StreamReader(res.Content.ReadAsStream()).ReadToEnd();
            return Text(body, !res.IsSuccessStatusCode);
        }
        catch (Exception ex)
        {
            return Text("GlowForge isn't answering. Is it running, with Settings › Local API turned on? (" + ex.Message + ")", true);
        }
    }

    static (int, string, string) ReadConfig()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "glowforge.json");
        try
        {
            var o = JsonNode.Parse(File.ReadAllText(file)) as JsonObject;
            if (o?["ApiEnabled"]?.GetValue<bool>() != true) return (0, null, "The local API is off. Turn on Settings › Local API for scripts and AI assistants in GlowForge.");
            int port = o["ApiPort"]?.GetValue<int>() ?? LocalApi.DefaultPort;
            var token = o["ApiToken"]?.GetValue<string>();
            return string.IsNullOrEmpty(token) ? (0, null, "GlowForge hasn't made an API token yet. Turn the local API on in Settings.") : (port, token, null);
        }
        catch (Exception ex) { return (0, null, "Couldn't read GlowForge's settings: " + ex.Message); }
    }

    static JsonObject Text(string s, bool isError) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = s }),
        ["isError"] = isError,
    };
}
