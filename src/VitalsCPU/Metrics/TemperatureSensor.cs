using System.Security.Principal;
using LibreHardwareMonitor.Hardware;

namespace VitalsCPU.Metrics;

public static class SensorPick
{
    /// <summary>
    /// Index of the sensor that best represents "the CPU temperature", or -1 if none does.
    /// Package first, then AMD's Tctl/Tdie, then the hottest individual core. Vendors differ
    /// enough that this order is a starting point rather than a law — a CPU exposing something
    /// none of the three rules match wants a fourth rule, not a hard-coded chip name.
    /// </summary>
    public static int Choose(IReadOnlyList<(string Name, double Value)> sensors)
    {
        for (var i = 0; i < sensors.Count; i++)
        {
            if (Mentions(sensors[i].Name, "package"))
            {
                return i;
            }
        }

        for (var i = 0; i < sensors.Count; i++)
        {
            if (Mentions(sensors[i].Name, "tctl") || Mentions(sensors[i].Name, "tdie"))
            {
                return i;
            }
        }

        var hottest = -1;
        var hottestValue = double.NegativeInfinity;

        for (var i = 0; i < sensors.Count; i++)
        {
            if (Mentions(sensors[i].Name, "core") && sensors[i].Value > hottestValue)
            {
                hottest = i;
                hottestValue = sensors[i].Value;
            }
        }

        return hottest;
    }

    private static bool Mentions(string name, string fragment) =>
        name.Contains(fragment, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// CPU temperature, which on Windows means a kernel-mode driver and therefore means this
/// class may simply not work. Every failure path ends in <see cref="Read"/> returning null
/// with a human-readable <see cref="UnavailableReason"/>: the spec forbids elevating,
/// prompting, or letting a refused driver take the overlay down with it.
/// </summary>
public sealed class TemperatureSensor : IDisposable
{
    private const string LogKey = "temperature";

    private readonly Computer? _computer;
    private readonly IHardware? _cpu;
    private readonly ISensor? _sensor;

    public TemperatureSensor()
    {
        try
        {
            _computer = new Computer { IsCpuEnabled = true };
            _computer.Open();

            foreach (var hardware in _computer.Hardware)
            {
                if (hardware.HardwareType != HardwareType.Cpu)
                {
                    continue;
                }

                hardware.Update();

                // A sensor reading exactly 0 °C is a sensor that is not reading: virtual machines
                // expose the CPU node with every temperature pinned at zero. Treating it as a
                // real value would put a confident "0°" on the overlay.
                var temperatures = hardware.Sensors
                    .Where(s => s.SensorType == SensorType.Temperature && s.Value is > 0)
                    .ToList();

                var index = SensorPick.Choose(
                    temperatures.Select(s => (s.Name, (double)s.Value!.Value)).ToList());

                if (index >= 0)
                {
                    _cpu = hardware;
                    _sensor = temperatures[index];
                    break;
                }
            }

            if (_sensor is null)
            {
                UnavailableReason = IsElevated
                    ? "this hardware exposes no CPU temperature sensor"
                    : "needs administrator — the sensor driver cannot load unelevated";
            }
        }
        catch (Exception ex)
        {
            UnavailableReason = IsElevated
                ? $"the sensor driver would not load ({ex.GetType().Name}) — Memory Integrity (HVCI) refuses it on some machines"
                : "needs administrator — the sensor driver cannot load unelevated";
        }

        if (UnavailableReason is not null)
        {
            Log.Once(LogKey, $"temperature unavailable: {UnavailableReason}");
        }
    }

    /// <summary>Only used to word <see cref="UnavailableReason"/>. Never to request elevation.</summary>
    public static bool IsElevated { get; } = DetectElevation();

    public bool Available => _sensor is not null;

    public string? UnavailableReason { get; }

    public double? Read()
    {
        if (_cpu is null || _sensor is null)
        {
            return null;
        }

        try
        {
            _cpu.Update();
            return _sensor.Value is > 0 ? _sensor.Value : null;
        }
        catch (Exception ex)
        {
            Log.Once("temperature-read", $"temperature read failed: {ex.Message}");
            return null;
        }
    }

    public void Dispose()
    {
        try
        {
            _computer?.Close();
        }
        catch
        {
            // Closing a driver that never opened is not worth a crash on the way out.
        }
    }

    private static bool DetectElevation()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }
}
