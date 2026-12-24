using CpuSpikeWatcher.Core.Thermal;

namespace CpuSpikeWatcher.Core.Tests.Thermal;

/// <summary>Builders for sensor readings and thermal summaries.</summary>
internal static class Sensors
{
    public static SensorReading Temp(string name, double value, SensorGroup group = SensorGroup.Cpu, string hardware = "Intel Core i7") =>
        new($"{hardware}/{name}", name, group, hardware, SensorKind.Temperature, value);

    public static SensorReading Fan(string name, double rpm, string hardware = "Nuvoton NCT6798D") =>
        new($"{hardware}/{name}", name, SensorGroup.Board, hardware, SensorKind.Fan, rpm);

    /// <summary>A CPU package temperature and one fan, as most desktops report.</summary>
    public static IReadOnlyList<SensorReading> Cpu(double celsius, double? fanRpm = null) =>
        fanRpm is { } rpm ? [Temp("CPU Package", celsius), Fan("Fan #1", rpm)] : [Temp("CPU Package", celsius)];

    public static ThermalSummary Summary(double seconds, double? cpu = null, double? gpu = null, double? zone = null, params double[] fans) => new()
    {
        Timestamp = TestTime.At(seconds),
        CpuC = cpu,
        GpuC = gpu,
        ZoneC = zone,
        Fans = fans.Select((rpm, i) => new FanSpeed($"Fan #{i + 1}", rpm)).ToList(),
    };
}
