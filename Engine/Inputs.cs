using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace GlowForge.Engine;

// ---------------- Audio: WASAPI loopback (whatever plays on the speakers) ----------------

public sealed class AudioInput : IDisposable
{
    const int N = 2048, Bands = 32;
    WasapiLoopbackCapture cap;
    readonly float[] ring = new float[N];
    int ringPos, fresh;
    readonly float[] raw = new float[Bands];
    readonly float[] smooth = new float[Bands];
    readonly float[] re = new float[N], im = new float[N];
    readonly object l = new();
    long lastData, nextStart, nextDeviceCheck;
    string deviceId;                 // the speaker being listened to
    Task deviceCheck = Task.CompletedTask;
    volatile bool disposed;

    // Beat detection: spectral flux of the bass bins (how much louder they got since the last frame) against an
    // adaptive threshold of the last ~1.5 s, with a 250 ms refractory time. BPM from the median gap between beats.
    readonly float[] prevMag = new float[64];
    readonly Queue<float> flux = new();
    readonly List<long> onsets = new();
    long lastOnset;
    int beats;
    float bpm;

    void EnsureStarted()
    {
        if (cap != null) { FollowDefault(); return; }
        if (Environment.TickCount64 < nextStart) return;
        nextStart = Environment.TickCount64 + 5000;
        try
        {
            var dev = WasapiLoopbackCapture.GetDefaultLoopbackCaptureDevice();
            deviceId = dev.ID;
            var c = new WasapiLoopbackCapture(dev);
            c.DataAvailable += OnData;
            c.RecordingStopped += (_, _) => { if (cap == c) cap = null; try { c.Dispose(); } catch { } };
            cap = c;
            c.StartRecording();
        }
        catch { cap = null; }
    }

    // Windows' sound output was switched (speakers to headset): the old one goes quiet, so listen to the new one.
    // Checked every 2 s on a pool thread, so the lighting thread never waits for the audio service.
    void FollowDefault()
    {
        if (Environment.TickCount64 < nextDeviceCheck || !deviceCheck.IsCompleted) return;
        nextDeviceCheck = Environment.TickCount64 + 2000;
        var c = cap;
        deviceCheck = Task.Run(() =>
        {
            try
            {
                using var now = WasapiLoopbackCapture.GetDefaultLoopbackCaptureDevice();
                if (now.ID == deviceId || disposed) return;
                nextStart = 0;
                c?.StopRecording();   // RecordingStopped clears `cap`; the next frame starts on the new device
            }
            catch { }   // no output device right now
        });
    }

    void OnData(object sender, WaveInEventArgs e)
    {
        var c = cap;
        if (c == null) return;
        var fmt = c.WaveFormat;
        int ch = fmt.Channels, bytes = fmt.BitsPerSample / 8;
        if (bytes == 0) return;
        int frames = e.BytesRecorded / (bytes * ch);
        for (int i = 0; i < frames; i++)
        {
            float sum = 0;
            for (int k = 0; k < ch; k++)
            {
                int off = (i * ch + k) * bytes;
                sum += fmt.Encoding == WaveFormatEncoding.IeeeFloat || bytes == 4 && fmt.Encoding == WaveFormatEncoding.Extensible
                    ? BitConverter.ToSingle(e.Buffer, off)
                    : BitConverter.ToInt16(e.Buffer, off) / 32768f;
            }
            ring[ringPos] = sum / ch;
            ringPos = (ringPos + 1) % N;
        }
        fresh += frames;
        if (fresh >= 512) { fresh = 0; Analyze(fmt.SampleRate); }
    }

    void Analyze(int rate)
    {
        for (int i = 0; i < N; i++)
        {
            float w = 0.5f - 0.5f * MathF.Cos(2 * MathF.PI * i / (N - 1));
            re[i] = ring[(ringPos + i) % N] * w;
            im[i] = 0;
        }
        Fft(re, im);
        float binHz = (float)rate / N;
        DetectBeat(binHz);
        var outB = new float[Bands];
        for (int b = 0; b < Bands; b++)
        {
            float f0 = 40 * MathF.Pow(16000f / 40, (float)b / Bands);
            float f1 = 40 * MathF.Pow(16000f / 40, (float)(b + 1) / Bands);
            int i0 = Math.Max(1, (int)(f0 / binHz)), i1 = Math.Max(i0, Math.Min(N / 2 - 1, (int)(f1 / binHz)));
            float m = 0;
            for (int i = i0; i <= i1; i++) m = MathF.Max(m, MathF.Sqrt(re[i] * re[i] + im[i] * im[i]));
            float db = 20 * MathF.Log10(m / (N / 4f) + 1e-9f);
            // gentle tilt so highs (naturally quieter) still move the bars
            db += b * 0.35f;
            outB[b] = Math.Clamp((db + 65) / 55, 0, 1);
        }
        lock (l) { Array.Copy(outB, raw, Bands); lastData = Environment.TickCount64; }
    }

    static void Fft(float[] re, float[] im)
    {
        int n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            double ang = -2 * Math.PI / len;
            float wr = (float)Math.Cos(ang), wi = (float)Math.Sin(ang);
            for (int i = 0; i < n; i += len)
            {
                float cr = 1, ci = 0;
                for (int k = 0; k < len / 2; k++)
                {
                    int a = i + k, b = a + len / 2;
                    float tr = re[b] * cr - im[b] * ci, ti = re[b] * ci + im[b] * cr;
                    re[b] = re[a] - tr; im[b] = im[a] - ti;
                    re[a] += tr; im[a] += ti;
                    float nr = cr * wr - ci * wi;
                    ci = cr * wi + ci * wr; cr = nr;
                }
            }
        }
    }

    void DetectBeat(float binHz)
    {
        int i0 = Math.Max(1, (int)(40 / binHz)), i1 = Math.Min(prevMag.Length - 1, (int)(160 / binHz));
        float f = 0;
        for (int i = i0; i <= i1; i++)
        {
            float m = MathF.Log(1 + MathF.Sqrt(re[i] * re[i] + im[i] * im[i]));
            f += MathF.Max(0, m - prevMag[i]);
            prevMag[i] = m;
        }
        flux.Enqueue(f);
        while (flux.Count > 130) flux.Dequeue();          // ~1.5 s at 512-sample hops
        if (flux.Count < 20) return;
        float mean = flux.Average(), sd = MathF.Sqrt(flux.Average(x => (x - mean) * (x - mean)));
        long now = Environment.TickCount64;
        if (f > mean + 1.6f * sd && f > 0.05f && now - lastOnset > 250)
        {
            lock (l)
            {
                if (lastOnset > 0) { onsets.Add(now - lastOnset); if (onsets.Count > 24) onsets.RemoveAt(0); }
                lastOnset = now;
                beats++;
                if (onsets.Count >= 6)
                {
                    var gaps = onsets.Where(g => g is > 270 and < 1500).OrderBy(g => g).ToList();
                    if (gaps.Count >= 4)
                    {
                        float b = 60000f / gaps[gaps.Count / 2];
                        while (b < 70) b *= 2;
                        while (b > 180) b /= 2;
                        bpm = bpm == 0 ? b : bpm + (b - bpm) * 0.3f;
                    }
                }
            }
        }
    }

    public void Snapshot(AudioState st, float dt)
    {
        EnsureStarted();
        bool silent;
        lock (l) silent = Environment.TickCount64 - lastData > 250;
        float up = MathF.Min(1, dt * 30), down = MathF.Min(1, dt * 7);
        lock (l)
            for (int i = 0; i < Bands; i++)
            {
                float target = silent ? 0 : raw[i];
                smooth[i] += (target - smooth[i]) * (target > smooth[i] ? up : down);
                st.Bands[i] = smooth[i];
            }
        st.Bass = Avg(st.Bands, 0, 5);
        st.Mid = Avg(st.Bands, 5, 16);
        st.High = Avg(st.Bands, 16, Bands);
        st.Level = Avg(st.Bands, 0, Bands);
        lock (l)
        {
            long since = Environment.TickCount64 - lastOnset;
            st.Beat = silent || lastOnset == 0 ? 0 : MathF.Max(0, 1 - since / 200f);
            st.Beats = beats;
            if (silent && Environment.TickCount64 - lastData > 4000) { bpm = 0; onsets.Clear(); }
            st.Bpm = bpm;
        }
    }

    static float Avg(float[] a, int from, int to)
    {
        float s = 0;
        for (int i = from; i < to; i++) s += a[i];
        return s / (to - from);
    }

    public void Dispose()
    {
        disposed = true;
        var c = cap;
        try { c?.StopRecording(); } catch { }
        try { c?.Dispose(); } catch { }
        cap = null;
    }
}

// ---------------- Screen: small downscaled grab of the main monitor ----------------

public sealed class ScreenInput : IDisposable
{
    public const int W = 64, H = 36;
    DuplicationCapture dupl;
    readonly Rgba[] grabBuf = new Rgba[W * H];
    long dupRetry;
    public static volatile string Method = "";
    public static volatile int Monitor;   // 0 = main monitor, 1 = the next one... (DuplicationCapture.Monitors order)
    int openMonitor = -1;
    readonly Rgba[] px = new Rgba[W * H];
    readonly object l = new();
    long wantedUntil;
    volatile bool run = true;
    Thread thread;

    public void Want()
    {
        wantedUntil = Environment.TickCount64 + 1000;
        if (thread == null)
        {
            thread = new Thread(Loop) { IsBackground = true, Name = "GlowForge screen" };
            thread.Start();
        }
    }

    void Loop()
    {
        IntPtr mdc = IntPtr.Zero, dib = IntPtr.Zero, bits = IntPtr.Zero;
        while (run)
        {
            if (Environment.TickCount64 > wantedUntil)
            {
                // nobody watches: let go of the duplication so the GPU and games aren't touched
                dupl?.Dispose(); dupl = null;
                Thread.Sleep(200); continue;
            }
            int mon = Monitor;
            if (dupl != null && openMonitor != mon) { dupl.Dispose(); dupl = null; dupRetry = 0; }   // another monitor was picked
            if (dupl == null && Environment.TickCount64 >= dupRetry)
            {
                openMonitor = mon;
                dupl = DuplicationCapture.TryCreate(mon);
                if (dupl == null) dupRetry = Environment.TickCount64 + 5000;
            }
            if (dupl != null)
            {
                bool ok;
                // grab outside the lock: AcquireNextFrame waits up to 30 ms on a still screen
                try { ok = dupl.Grab(grabBuf, W, H); } catch { ok = false; }
                if (ok) lock (l) { Array.Copy(grabBuf, px, px.Length); frame++; }
                if (ok) { Method = "Desktop Duplication"; Thread.Sleep(16); continue; }
                dupl.Dispose(); dupl = null;
                dupRetry = Environment.TickCount64 + 1000;
            }
            Method = "GDI";
            try
            {
                IntPtr sdc = GetDC(IntPtr.Zero);
                if (mdc == IntPtr.Zero)
                {
                    mdc = CreateCompatibleDC(sdc);
                    var bi = new BITMAPINFO { biSize = 40, biWidth = W, biHeight = -H, biPlanes = 1, biBitCount = 32 };
                    dib = CreateDIBSection(mdc, ref bi, 0, out bits, IntPtr.Zero, 0);
                    SelectObject(mdc, dib);
                    SetStretchBltMode(mdc, 4);
                    SetBrushOrgEx(mdc, 0, 0, IntPtr.Zero);
                }
                var ms = DuplicationCapture.Monitors();
                var mb = ms[Math.Clamp(mon, 0, ms.Count - 1)];
                StretchBlt(mdc, 0, 0, W, H, sdc, mb.X, mb.Y, mb.Width, mb.Height, 0x00CC0020);
                ReleaseDC(IntPtr.Zero, sdc);
                lock (l)
                    unsafe
                    {
                        byte* p = (byte*)bits;
                        for (int i = 0; i < W * H; i++)
                            px[i] = new Rgba(p[i * 4 + 2] / 255f, p[i * 4 + 1] / 255f, p[i * 4] / 255f);
                        frame++;
                    }
            }
            catch { }
            Thread.Sleep(33);
        }
        dupl?.Dispose(); dupl = null;
        if (dib != IntPtr.Zero) DeleteObject(dib);
        if (mdc != IntPtr.Zero) DeleteDC(mdc);
    }

    long frame;   // counts captured frames: the engine renders at 60 FPS, the screen is grabbed at ~30

    public void Snapshot(ScreenState s)
    {
        if (s.Px.Length != px.Length) s.Px = new Rgba[px.Length];
        s.W = W; s.H = H;
        float r = 0, g = 0, b = 0;
        lock (l)
        {
            if (s.Frame == frame && frame != 0) return;   // nothing new since the last snapshot
            s.Frame = frame;
            Array.Copy(px, s.Px, px.Length);
            foreach (var p in px) { r += p.R; g += p.G; b += p.B; }
        }
        s.Avg = new Rgba(r / px.Length, g / px.Length, b / px.Length);
    }

    public void Dispose() => run = false;

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFO
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        public int colors;
    }

    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFO bi, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] static extern bool SetBrushOrgEx(IntPtr dc, int x, int y, IntPtr old);
    [DllImport("gdi32.dll")] static extern bool StretchBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, uint rop);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
}

// ---------------- Sensors: CPU load (GetSystemTimes) + NVIDIA GPU via NVML ----------------

public sealed class SensorInput : IDisposable
{
    float cpu, gpuLoad, gpuTemp;
    long wantedUntil;
    volatile bool run = true;
    Thread thread;
    IntPtr gpu;
    bool nvmlOk, nvmlTried;

    public void Want()
    {
        wantedUntil = Environment.TickCount64 + 3000;
        if (thread == null)
        {
            thread = new Thread(Loop) { IsBackground = true, Name = "GlowForge sensors" };
            thread.Start();
        }
    }

    void Loop()
    {
        long pi = 0, pk = 0, pu = 0;
        while (run)
        {
            if (Environment.TickCount64 > wantedUntil) { Thread.Sleep(500); continue; }
            if (GetSystemTimes(out long idle, out long kernel, out long user))
            {
                long di = idle - pi, dt = kernel - pk + user - pu;
                if (pk != 0 && dt > 0) cpu = Math.Clamp(1 - (float)di / dt, 0, 1);
                pi = idle; pk = kernel; pu = user;
            }
            if (!nvmlTried)
            {
                nvmlTried = true;
                try { nvmlOk = nvmlInit_v2() == 0 && nvmlDeviceGetHandleByIndex_v2(0, out gpu) == 0; } catch { nvmlOk = false; }
            }
            if (nvmlOk)
            {
                try
                {
                    if (nvmlDeviceGetTemperature(gpu, 0, out uint t) == 0) gpuTemp = t;
                    if (nvmlDeviceGetUtilizationRates(gpu, out NvUtil u) == 0) gpuLoad = u.gpu / 100f;
                }
                catch { nvmlOk = false; }
            }
            Thread.Sleep(1000);
        }
    }

    public void Snapshot(SensorState s) { s.Cpu = cpu; s.GpuLoad = gpuLoad; s.GpuTemp = gpuTemp; }

    public void Dispose() => run = false;

    [StructLayout(LayoutKind.Sequential)] struct NvUtil { public uint gpu, mem; }
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("nvml.dll")] static extern int nvmlInit_v2();
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetHandleByIndex_v2(uint i, out IntPtr dev);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetTemperature(IntPtr dev, int sensor, out uint temp);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetUtilizationRates(IntPtr dev, out NvUtil u);
}

// ---------------- Keyboard hook (only installed while a reactive layer is on) ----------------

public static class KeyHook
{
    public static readonly ConcurrentQueue<int> Pressed = new();
    public static event Action KeyDown;   // raised inside the hook: handlers must return at once
    static readonly HashSet<int> down = new();
    static IntPtr hook;
    static HookProc proc;

    public static bool Installed => hook != IntPtr.Zero;

    public static void Install()
    {
        if (hook != IntPtr.Zero) return;
        proc = Callback;
        hook = SetWindowsHookEx(13, proc, GetModuleHandle(null), 0);
    }

    public static void Uninstall()
    {
        if (hook == IntPtr.Zero) return;
        UnhookWindowsHookEx(hook);
        hook = IntPtr.Zero;
        down.Clear();
        Pressed.Clear();
    }

    static IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            int msg = (int)wParam, vk = Marshal.ReadInt32(lParam);
            if (msg == 0x100 || msg == 0x104)
            {
                if (down.Add(vk) && Pressed.Count < 64) { Pressed.Enqueue(vk); KeyDown?.Invoke(); }
            }
            else if (msg == 0x101 || msg == 0x105) down.Remove(vk);
        }
        return CallNextHookEx(hook, code, wParam, lParam);
    }

    public static string OpenRgbName(int vk)
    {
        var k = (Keys)vk;
        if (k >= Keys.A && k <= Keys.Z) return k.ToString();
        if (k >= Keys.D0 && k <= Keys.D9) return ((char)('0' + (k - Keys.D0))).ToString();
        if (k >= Keys.F1 && k <= Keys.F24) return k.ToString();
        if (k >= Keys.NumPad0 && k <= Keys.NumPad9) return "Number Pad " + (k - Keys.NumPad0);
        return k switch
        {
            Keys.Escape => "Escape", Keys.Tab => "Tab", Keys.CapsLock => "Caps Lock",
            Keys.LShiftKey => "Left Shift", Keys.RShiftKey => "Right Shift",
            Keys.LControlKey => "Left Control", Keys.RControlKey => "Right Control",
            Keys.LWin => "Left Windows", Keys.RWin => "Right Windows",
            Keys.LMenu => "Left Alt", Keys.RMenu => "Right Alt", Keys.Apps => "Menu",
            Keys.Space => "Space", Keys.Return => "Enter", Keys.Back => "Backspace",
            Keys.Oemtilde => "`", Keys.OemMinus => "-", Keys.Oemplus => "=",
            Keys.OemOpenBrackets => "[", Keys.Oem6 => "]", Keys.Oem5 => "\\",
            Keys.Oem1 => ";", Keys.Oem7 => "'", Keys.Oemcomma => ",", Keys.OemPeriod => ".",
            Keys.OemQuestion => "/", Keys.OemBackslash => "\\",
            Keys.PrintScreen => "Print Screen", Keys.Scroll => "Scroll Lock", Keys.Pause => "Pause/Break",
            Keys.Insert => "Insert", Keys.Home => "Home", Keys.PageUp => "Page Up",
            Keys.Delete => "Delete", Keys.End => "End", Keys.PageDown => "Page Down",
            Keys.Up => "Up Arrow", Keys.Down => "Down Arrow", Keys.Left => "Left Arrow", Keys.Right => "Right Arrow",
            Keys.NumLock => "Num Lock", Keys.Divide => "Number Pad /", Keys.Multiply => "Number Pad *",
            Keys.Subtract => "Number Pad -", Keys.Add => "Number Pad +", Keys.Decimal => "Number Pad .",
            _ => null,
        };
    }

    delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, HookProc fn, IntPtr mod, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
}

// ---------------- Foreground app (for auto profile switching) ----------------

public static class Foreground
{
    public static string ExeName()
    {
        try
        {
            var h = GetForegroundWindow();
            if (h == IntPtr.Zero) return null;
            GetWindowThreadProcessId(h, out uint pid);
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName;
        }
        catch { return null; }
    }

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
}
