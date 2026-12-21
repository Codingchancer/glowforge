using GlowForge.Engine;

namespace GlowForge.Drivers;

// A built-in device driver. Detect() runs on a background thread; Send() on the light engine thread.
public interface IRgbDriver
{
    string Name { get; }
    List<RgbDevice> Detect(AppConfig cfg);
    // Returns true if anything was written (or queued for Flush), false if the driver skipped this frame.
    // Throws IOException when the device didn't accept the data, so the engine can notice a dead device.
    // `colors` is reused for the next frame after Send returns: copy what must be kept.
    bool Send(RgbDevice d, uint[] colors);
    // true = Send is called every frame (the driver throttles and tracks changes itself)
    bool AlwaysSend => false;
    // called after Send for all of a driver's devices in one frame; throws IOException on failure
    void Flush() { }
    // before sleep or exit: a driver that queues its writes sends what's still waiting, for at most `ms`
    void Drain(int ms) { }
    // before the last frame (exit, sleep): the next Send goes out at once, past the driver's own pacing and game mode
    void ResetThrottle() { }
    void Close();
}

public static class DriverHelp
{
    public static void Sleep(int ms) => Thread.Sleep(ms);

    public static byte R(uint c) => (byte)(c & 0xFF);
    public static byte G(uint c) => (byte)((c >> 8) & 0xFF);
    public static byte B(uint c) => (byte)((c >> 16) & 0xFF);
}
