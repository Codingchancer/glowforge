using System.Text;

namespace GlowForge.Drivers;

// Read-only check: lists the devices the built-in drivers would use, without sending them anything.
// Writes probe.txt next to the exe.
static class Probe
{
    public static void Run(string[] args)
    {
        var sb = new StringBuilder();
        // Gigabyte/ITE, Corsair, Logitech, then Lian Li (UNI hubs, case and fan controllers), Nuvoton (chip in some
        // Lian Li and other fan/RGB controllers) and NZXT, so a device that isn't found shows up here with its ids
        foreach (ushort vid in new ushort[] { 0x048D, 0x1B1C, 0x046D, 0x0CF2, 0x0416, 0x1E71 })
            foreach (var d in HidDevice.Enumerate(vid))
                sb.AppendLine($"HID {d.Vid:X4}:{d.Pid:X4} page {d.UsagePage:X4} usage {d.Usage:X4} in {d.InLen} out {d.OutLen} feat {d.FeatLen} \"{d.Product}\"");

        try
        {
            if (NvApi.Load() && NvApi.Initialize() == 0)
            {
                var h = new IntPtr[64];
                NvApi.EnumPhysicalGPUs(h, out int n);
                for (int i = 0; i < n; i++)
                    if (NvApi.GetPCIIdentifiers(h[i], out uint dev, out uint sub, out _, out _) == 0)
                    {
                        sb.AppendLine($"GPU {i}: device {dev:X8} subsystem {sub:X8}");
                        if (args.Contains("--gpu"))
                            for (int a = 0; a < 3; a++)
                            {
                                var w = new byte[8]; w[0] = 0xAB;
                                int ws = NvApi.WriteStatus(h[i], 0x71, w);
                                var r = new byte[4];
                                int rs = NvApi.ReadStatus(h[i], 0x71, r);
                                sb.AppendLine($"  handshake {a}: write status {ws}, read status {rs}, reply {BitConverter.ToString(r)}");
                                Thread.Sleep(100);
                            }
                    }
            }
            else sb.AppendLine("NVAPI not available");
        }
        catch (Exception ex) { sb.AppendLine("NVAPI error: " + ex.Message); }

        if (args.Contains("--gpu-scan")) GpuScan(sb);
        if (args.Contains("--fans")) Fans(sb);
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "probe.txt"), sb.ToString());
    }

    // Fan headers with speed and raw control registers (needs admin). Only reads; can run next to GlowForge.
    static void Fans(StringBuilder sb)
    {
        try
        {
            var pc = new LibreHardwareMonitor.Hardware.Computer { IsMotherboardEnabled = true };
            pc.Open();
            foreach (var h in Engine.FanService.All(pc.Hardware))
            {
                h.Update();
                foreach (var s in h.Sensors)
                    if (s.SensorType is LibreHardwareMonitor.Hardware.SensorType.Fan or LibreHardwareMonitor.Hardware.SensorType.Control)
                        sb.AppendLine($"{s.SensorType} {s.Index} \"{s.Name}\": {s.Value:0.0}");
                if (Engine.FanGuard.ChipOf(h) is not { } chip) continue;
                var read = chip.GetType().GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)
                    .FirstOrDefault(m => m.Name == "ReadByte" && m.GetParameters().Length == 2);
                if (read == null) continue;
                foreach (byte reg in new byte[] { 0x13, 0x15, 0x16, 0x17, 0x7F, 0xA7, 0x63, 0x6B, 0x73, 0x7B, 0xA3 })
                    sb.AppendLine($"reg {reg:X2} = {read.Invoke(chip, new object[] { reg, false }):X2}");
            }
            pc.Close();
        }
        catch (Exception ex) { sb.AppendLine("fans error: " + ex.Message); }
    }

    // Finds which NVAPI I2C setting reaches the RGB chip at 0x71. Reads first; the 0xAB handshake
    // (the same one OpenRGB's detection sends) is only written where a read already worked.
    static void GpuScan(StringBuilder sb)
    {
        try
        {
            if (!NvApi.Load() || NvApi.Initialize() != 0) { sb.AppendLine("scan: NVAPI not available"); return; }
            var h = new IntPtr[64];
            NvApi.EnumPhysicalGPUs(h, out int n);
            for (int i = 0; i < n; i++)
            {
                sb.AppendLine($"scan GPU {i}:");
                foreach (bool ddc in new[] { false, true })
                    for (byte port = 0; port <= 3; port++)
                    {
                        var r = new byte[1];
                        int rs = NvApi.TestRead(h[i], 0x71, r, port, true, ddc);
                        sb.AppendLine($"  port {port} ddc {(ddc ? 1 : 0)}: read 0x71 status {rs} byte {r[0]:X2}");
                        if (rs != 0 || ddc) continue;
                        var w = new byte[8]; w[0] = 0xAB;
                        int ws = NvApi.TestWrite(h[i], 0x71, w, port);
                        var rr = new byte[4];
                        int rs2 = NvApi.TestRead(h[i], 0x71, rr, port);
                        sb.AppendLine($"    handshake: write {ws}, read {rs2}, reply {BitConverter.ToString(rr)}");
                    }
                var x = new byte[1];
                sb.AppendLine($"  no port id: read 0x71 status {NvApi.TestRead(h[i], 0x71, x, 0, false)}");
                // read-only sweep of port 1: does anything at all answer on this bus?
                var hits = new List<string>();
                int firstErr = 0;
                for (byte a = 0x08; a < 0x78; a++)
                {
                    var b = new byte[1];
                    int st = NvApi.TestRead(h[i], a, b, 1);
                    if (st == 0) hits.Add($"{a:X2}"); else if (firstErr == 0) firstErr = st;
                }
                sb.AppendLine($"  port 1 read sweep: answered [{string.Join(" ", hits)}], other status {firstErr}");
            }
        }
        catch (Exception ex) { sb.AppendLine("scan error: " + ex); }
    }
}
