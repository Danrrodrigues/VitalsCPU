using System.Management;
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

public static class AcpiPick
{
    /// <summary>
    /// The one temperature to show, in Celsius, out of however many thermal zones a machine
    /// publishes — or null if none of them is saying anything useful. ACPI reports tenths of
    /// a Kelvin, and a zone that is not wired to anything reports a constant: 0, or 2732 —
    /// which is 0 °C and the reason the floor here is 5 °C rather than 0. A running computer
    /// is not at four degrees in any room anyone works in, so nothing real is lost to that
    /// floor and the commonest dead-zone constant is rejected by it. The hottest plausible
    /// zone wins, for the same reason the hottest core does in <see cref="SensorPick"/> — on
    /// a laptop the CPU is normally the hottest thing in the chassis.
    /// </summary>
    public static double? Choose(IReadOnlyList<uint> tenthsOfKelvin)
    {
        double? hottest = null;

        foreach (var raw in tenthsOfKelvin)
        {
            var celsius = raw / 10.0 - 273.15;

            if (celsius is >= 5 and < 150 && (hottest is null || celsius > hottest))
            {
                hottest = celsius;
            }
        }

        return hottest;
    }
}

/// <summary>
/// Trusts a thermal-zone reading only once it has been seen to change.
///
/// A zone that is not wired to a sensor still answers, with a constant: 0 °C in a virtual
/// machine, or — observed on an i7-10750H laptop — a flat 95.1 °C across 176 consecutive
/// fifteen-second windows while the CPU wandered between 7% and 30%. That is the zone
/// reporting a trip point rather than a temperature, and nothing about a single reading
/// tells you which one you are holding. Movement does.
///
/// The cost is honest: on a machine whose zone does work, the reading is withheld until it
/// first moves. Late beats wrong, for a number whose whole job is to be believed.
/// </summary>
public sealed class SteadyReadingFilter
{
    private double? _first;
    private bool _proven;

    /// <summary>The reading, or null while the zone has still said only one thing.</summary>
    public double? Accept(double value)
    {
        if (_proven)
        {
            return value;
        }

        if (_first is null)
        {
            _first = value;
            return null;
        }

        // ponytail: plain inequality, no tolerance band. A sensor that resolves to whole
        // degrees still crosses one eventually; a constant never moves at all. If some
        // machine turns out to dither by ±0.1 around a dead value, this wants a band.
        if (Math.Abs(value - _first.Value) < 0.001)
        {
            return null;
        }

        _proven = true;
        return value;
    }
}

/// <summary>
/// CPU temperature out of the ACPI thermal zone, read over WMI. No kernel driver is involved,
/// which is the entire point of it: Windows 11 with Memory Integrity on refuses to load
/// LibreHardwareMonitor's driver, and this still works on the machines that have a zone.
/// Plenty do not — many desktops expose none — and the query needs administrator like every
/// other <c>root\WMI</c> query. Both of those end as a null reading rather than an exception.
/// </summary>
internal sealed class AcpiThermalZone : IDisposable
{
    private readonly ManagementObjectSearcher _searcher = new(
        new ManagementScope(@"\\.\root\WMI"),
        new ObjectQuery("SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature"));

    private readonly SteadyReadingFilter _filter = new();

    /// <summary>The zone, or null if this machine has none readable from this process.</summary>
    public static AcpiThermalZone? TryOpen()
    {
        var zone = new AcpiThermalZone();

        // Opens on a plausible value, not on a trusted one — <see cref="SteadyReadingFilter"/>
        // cannot say whether a zone is alive until it has two readings to compare, and the
        // second one is two seconds away.
        if (zone.Query() is not null)
        {
            return zone;
        }

        zone.Dispose();
        return null;
    }

    public double? Read() => Query() is { } value ? _filter.Accept(value) : null;

    private double? Query()
    {
        try
        {
            using var results = _searcher.Get();
            var raw = new List<uint>();

            foreach (var zone in results)
            {
                using (zone)
                {
                    if (zone["CurrentTemperature"] is uint value)
                    {
                        raw.Add(value);
                    }
                }
            }

            return AcpiPick.Choose(raw);
        }
        catch (Exception ex)
        {
            // Access denied unelevated, "not supported" where the BIOS wired no zone, and a
            // WMI service that is having a bad day all arrive here. None of them is worth
            // more than a null.
            Log.Once("acpi-thermal", $"ACPI thermal zone unreadable: {ex.Message}");
            return null;
        }
    }

    public void Dispose() => _searcher.Dispose();
}

/// <summary>
/// CPU temperature, which on Windows means a kernel-mode driver and therefore means this
/// class may simply not work. Two sources are tried — LibreHardwareMonitor's driver, then the
/// ACPI thermal zone — and every failure path ends in <see cref="Read"/> returning null with a
/// human-readable <see cref="UnavailableReason"/>: the spec forbids elevating, prompting, or
/// letting a refused driver take the overlay down with it.
/// </summary>
public sealed class TemperatureSensor : IDisposable
{
    private const string LogKey = "temperature";

    private readonly Computer? _computer;
    private readonly IHardware? _cpu;
    private readonly ISensor? _sensor;
    private readonly AcpiThermalZone? _acpi;

    public TemperatureSensor()
    {
        string? driverProblem = null;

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

        }
        catch (Exception ex)
        {
            driverProblem = $"the sensor driver would not load ({ex.GetType().Name})";
        }

        // The driver is the better reading when it works — a package sensor sits on the CPU
        // die, where a thermal zone is wherever the board happened to put a thermistor — so
        // the zone is consulted only when the driver gave nothing. On Windows 11 with Memory
        // Integrity on, that is most machines: the driver is on Microsoft's blocklist and
        // never loads, elevated or not.
        if (_sensor is null)
        {
            _acpi = AcpiThermalZone.TryOpen();
        }

        if (_sensor is null && _acpi is null)
        {
            driverProblem ??= "the sensor driver published no temperature — Memory Integrity (HVCI) blocks it on Windows 11";

            UnavailableReason = IsElevated
                ? $"{driverProblem}, and this machine exposes no readable ACPI thermal zone"
                : "needs administrator — neither the sensor driver nor the ACPI thermal zone reads unelevated";

            Log.Once(LogKey, $"temperature unavailable: {UnavailableReason}");
        }
    }

    /// <summary>Only used to word <see cref="UnavailableReason"/>. Never to request elevation.</summary>
    public static bool IsElevated { get; } = DetectElevation();

    public bool Available => _sensor is not null || _acpi is not null;

    public string? UnavailableReason { get; }

    public double? Read()
    {
        if (_cpu is not null && _sensor is not null)
        {
            try
            {
                _cpu.Update();

                if (_sensor.Value is > 0)
                {
                    return _sensor.Value;
                }
            }
            catch (Exception ex)
            {
                Log.Once("temperature-read", $"temperature read failed: {ex.Message}");
            }
        }

        return _acpi?.Read();
    }

    public void Dispose()
    {
        try
        {
            _computer?.Close();
            _acpi?.Dispose();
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
