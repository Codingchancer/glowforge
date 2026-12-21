using GlowForge.Engine;
using LibreHardwareMonitor.Hardware;
using Xunit;

public class SensorMemoryTests
{
    // The library keeps a 24-hour log of every sensor unless told not to; over a day that is tens of MB nobody reads.
    [Fact]
    public void Sensor_library_keeps_no_log_and_values_still_read()
    {
        var pc = new Computer { IsMemoryEnabled = true };
        pc.Open();
        try
        {
            var all = pc.Hardware;
            for (int i = 0; i < 12; i++) foreach (var h in all) FanService.Update(h);
            var sensors = all.SelectMany(h => h.Sensors).ToList();
            Assert.NotEmpty(sensors);
            Assert.All(sensors, s => { Assert.Equal(TimeSpan.Zero, s.ValuesTimeWindow); Assert.Empty(s.Values); });
            Assert.Contains(sensors, s => s.Value is > 0);
        }
        finally { pc.Close(); }
    }
}
