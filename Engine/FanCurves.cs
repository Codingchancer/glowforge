using System.Text.Json.Serialization;

namespace GlowForge.Engine;

// A reusable fan curve (FanControl style). Several fans can share one, and Mix/Sync curves build on others.
// Kinds:
//   Graph    points temp:speed on one sensor, hysteresis + response time
//   Linear   two points (min temp → min speed, max temp → max speed), flat outside
//   Trigger  idle speed until the sensor reaches the load temp, load speed until it drops to the idle temp
//   Flat     one fixed speed
//   Mix      max / min / average / sum / subtract of other curves
//   Sync     the speed another fan header is running at, plus an offset
public sealed class FanCurve
{
    public string Id = Guid.NewGuid().ToString("N")[..8];
    public string Name = "Curve";
    public string Kind = "Graph";
    public string Sensor = FanService.CpuKey;
    public string Points = "40:30, 60:45, 75:70, 85:100";
    public float HystUp = 0, HystDown = 3;        // °C the temperature must rise / fall before the speed follows
    public float Response = 2;                    // s the change must last before the speed follows (filters spikes)
    public bool IgnoreHystAtEnds = true;          // below the first / above the last point react at once
    public float MinTemp = 40, MaxTemp = 80, MinSpeed = 30, MaxSpeed = 100;   // Linear
    public float IdleTemp = 50, LoadTemp = 70, IdleSpeed = 30, LoadSpeed = 80; // Trigger
    public float Value = 50;                      // Flat
    public string Fn = "Max";                     // Mix: Max, Min, Average, Sum, Subtract
    public List<string> Inputs = new();           // Mix: curve ids
    public string SyncFan = "";                   // Sync: fan header id
    public float Offset = 0;                      // Sync (and any curve): added to the result

    public static readonly string[] Kinds = { "Graph", "Linear", "Trigger", "Flat", "Mix", "Sync" };
    public static readonly string[] KindNames = { "Graph", "Linear", "Trigger (idle / load)", "Flat", "Mix of curves", "Follow another fan" };
    public static readonly string[] Fns = { "Max", "Min", "Average", "Sum", "Subtract" };

    // run-time state, not saved
    [JsonIgnore] internal float Held = float.NaN;        // speed the curve is holding
    [JsonIgnore] internal float HeldTemp;                // temperature it was set at
    [JsonIgnore] internal long PendingSince;             // when the temperature first left the hysteresis band
    [JsonIgnore] internal bool Loaded;                   // Trigger: in the load state

    public FanCurve Clone(string name)
    {
        var c = (FanCurve)MemberwiseClone();
        c.Id = Guid.NewGuid().ToString("N")[..8];
        c.Name = name;
        c.Inputs = new List<string>(Inputs);
        c.Held = float.NaN;
        return c;
    }

    public void Reset() { Held = float.NaN; PendingSince = 0; Loaded = false; }

    // True when curve `from` uses curve `id`, through mixes or through a followed fan's shared curve.
    public static bool Uses(string from, string id, IReadOnlyList<FanCurve> curves, IReadOnlyDictionary<string, FanSetting> fans, HashSet<string> seen = null)
    {
        if (from == id) return true;
        seen ??= new();
        if (!seen.Add(from)) return false;
        var c = curves.FirstOrDefault(x => x.Id == from);
        if (c == null) return false;
        if (c.Kind == "Mix") return c.Inputs.Any(i => Uses(i, id, curves, fans, seen));
        if (c.Kind == "Sync" && fans.TryGetValue(c.SyncFan, out var s) && s.Mode == "Shared") return Uses(s.CurveId, id, curves, fans, seen);
        return false;
    }

    // Uses sensor keys and curve kinds in plain words, for the curve list.
    public string Describe(Func<string, string> sensorName, Func<string, string> curveName, Func<string, string> fanName) => Kind switch
    {
        "Graph" => $"Graph on {sensorName(Sensor)}",
        "Linear" => $"{MinSpeed:0}% at {MinTemp:0} °C → {MaxSpeed:0}% at {MaxTemp:0} °C on {sensorName(Sensor)}",
        "Trigger" => $"{IdleSpeed:0}% until {LoadTemp:0} °C, {LoadSpeed:0}% until back to {IdleTemp:0} °C ({sensorName(Sensor)})",
        "Flat" => $"Always {Value:0}%",
        "Mix" => Inputs.Count == 0 ? "Mix: pick curves" : $"{Fn} of " + string.Join(", ", Inputs.Select(curveName)),
        "Sync" => $"Same as {fanName(SyncFan)}" + (Offset != 0 ? $" {Offset:+0;-0}%" : ""),
        _ => Kind,
    };
}

// Works out what every curve asks for, once per control tick.
public sealed class CurveSolver
{
    readonly Dictionary<string, FanCurve> curves;
    readonly Dictionary<string, float> temps;
    readonly Func<string, float?> fanPercent;
    readonly long now;
    readonly Dictionary<string, float?> done = new();
    readonly HashSet<string> busy = new();

    public CurveSolver(IEnumerable<FanCurve> all, Dictionary<string, float> temps, Func<string, float?> fanPercent, long now)
    {
        curves = all.GroupBy(c => c.Id).ToDictionary(g => g.Key, g => g.First());
        this.temps = temps;
        this.fanPercent = fanPercent;
        this.now = now;
    }

    // Null means "can't tell" (sensor gone, curve missing, or a loop of curves): the fan goes to 100% after a grace time.
    public float? Speed(string id)
    {
        if (id == null || !curves.TryGetValue(id, out var c)) return null;
        if (done.TryGetValue(id, out var v)) return v;
        if (!busy.Add(id)) return null;                 // a Mix that contains itself
        try
        {
            v = Solve(c);
            if (v is float f) v = Math.Clamp(f + (c.Kind == "Sync" ? 0 : c.Offset), 0, 100);
            done[id] = v;
            return v;
        }
        finally { busy.Remove(id); }
    }

    public float? Temp(string key) => FanService.TempFor(key, temps);

    float? Solve(FanCurve c)
    {
        switch (c.Kind)
        {
            case "Flat": return c.Value;
            case "Sync": return fanPercent(c.SyncFan) is float p ? Math.Clamp(p + c.Offset, 0, 100) : null;
            case "Mix":
            {
                // inputs that can't be read are left out (as FanControl does); none readable: unknown, so the fan goes to 100%
                var vals = new List<float>();
                foreach (var i in c.Inputs) if (Speed(i) is float s) vals.Add(s);
                // Subtract takes from the first: without it the result would mean something else
                if (c.Fn == "Subtract" && (c.Inputs.Count == 0 || Speed(c.Inputs[0]) == null)) return null;
                if (vals.Count == 0) return null;
                return c.Fn switch
                {
                    "Min" => vals.Min(),
                    "Average" => vals.Average(),
                    "Sum" => vals.Sum(),
                    "Subtract" => vals[0] - vals.Skip(1).Sum(),
                    _ => vals.Max(),
                };
            }
            case "Trigger":
            {
                if (Temp(c.Sensor) is not float t) return null;
                // the switch must hold for the response time, so one spike doesn't flip it
                bool want = c.Loaded ? t > c.IdleTemp : t >= c.LoadTemp;
                if (want != c.Loaded)
                {
                    if (c.PendingSince == 0) c.PendingSince = now;
                    if (now - c.PendingSince >= c.Response * 1000) { c.Loaded = want; c.PendingSince = 0; }
                }
                else c.PendingSince = 0;
                return c.Loaded ? c.LoadSpeed : c.IdleSpeed;
            }
            case "Linear":
            {
                if (Temp(c.Sensor) is not float t) return null;
                var pts = new List<(float, float)> { (c.MinTemp, c.MinSpeed), (Math.Max(c.MaxTemp, c.MinTemp + 0.1f), c.MaxSpeed) };
                return Hold(c, t, FanService.Curve(pts, t), pts);
            }
            default:
            {
                if (Temp(c.Sensor) is not float t) return null;
                var pts = FanService.ParsePoints(c.Points);
                return Hold(c, t, FanService.Curve(pts, t), pts);
            }
        }
    }

    // Hysteresis and response time: the speed only follows once the temperature has moved far enough, for long enough.
    float Hold(FanCurve c, float t, float want, List<(float t, float p)> pts)
    {
        if (float.IsNaN(c.Held)) { c.Held = want; c.HeldTemp = t; return want; }
        if (Math.Abs(want - c.Held) < 0.5f) { c.PendingSince = 0; c.HeldTemp = t; return c.Held; }
        bool up = want > c.Held;
        bool atEnd = c.IgnoreHystAtEnds && pts.Count > 0 && (t <= pts[0].t || t >= pts[^1].t);
        // at the first or last point: no hysteresis, no waiting, so idle and full speed are always reached
        if (atEnd) { c.PendingSince = 0; c.Held = want; c.HeldTemp = t; return want; }
        bool far = up ? t >= c.HeldTemp + c.HystUp : t <= c.HeldTemp - c.HystDown;
        if (!far) { c.PendingSince = 0; return c.Held; }
        if (c.PendingSince == 0) c.PendingSince = now;
        if (now - c.PendingSince < c.Response * 1000) return c.Held;
        c.PendingSince = 0;
        c.Held = want;
        c.HeldTemp = t;
        return want;
    }
}

// What calibration measured for one fan header.
public sealed class FanCalibration
{
    public string When = "";
    public float MaxRpm;
    public float StopPct;        // lowest % that still turns (going down)
    public float StartPct;       // lowest % that starts a stopped fan (going up)
    public string Table = "";    // "%:rpm, …" measured going down
    public bool NoFan;           // nothing turned even at 100%
    public bool NoControl;       // turns, but at the same speed whatever % is set (header in the wrong DC/PWM mode)

    public List<(float pct, float rpm)> Points() => FanService.ParsePairs(Table);

    // RPM the fan should reach at this %, from the measured table (null without a table)
    public float? RpmAt(float pct)
    {
        var p = Points();
        if (p.Count < 2) return null;
        p.Sort((a, b) => a.pct.CompareTo(b.pct));
        if (pct <= p[0].pct) return p[0].rpm;
        for (int i = 1; i < p.Count; i++)
            if (pct <= p[i].pct)
                return p[i - 1].rpm + (p[i].rpm - p[i - 1].rpm) * (pct - p[i - 1].pct) / Math.Max(0.01f, p[i].pct - p[i - 1].pct);
        return p[^1].rpm;
    }
}
