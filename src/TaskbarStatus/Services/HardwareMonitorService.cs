using LibreHardwareMonitor.Hardware;

namespace TaskbarStatus.Services;

/// <summary>One snapshot of sensor values. null = sensor not available.</summary>
public sealed record HardwareReadings{

    public float? CpuTemp, CpuLoad, GpuTemp, GpuLoad, RamUsedGb, RamFreeGb, VramUsedMb,VramTotalMb;
    public float? RamTotalGb => RamUsedGb + RamFreeGb;
}


/// <summary>
/// Reads sensors on a background loop and stores the newest snapshot in <see cref="Latest"/>.
/// The UI never calls into the sensors; it only reads <see cref="Latest"/> ("pull" model).
/// </summary>
public sealed class HardwareMonitorService : IDisposable
{
    private readonly Computer _computer = new() {
        IsCpuEnabled = true, 
        IsGpuEnabled = true,
        IsMemoryEnabled = true};

    public HardwareReadings Latest { get; private set; } = new();

    public void Start(TimeSpan interval)
    {
        Task.Run(async () =>
        {
            _computer.Open();
            while (true)
            {
                Latest = ReadDriver();
                await Task.Delay(interval);
            }
        });
    }

    private HardwareReadings ReadDriver()
    {
        HardwareReadings hardwarereading = new HardwareReadings();
        foreach (var hw in _computer.Hardware)
        {
            hw.Update();
            foreach(var sensor in hw.Sensors){    
                switch (sensor.SensorType, sensor.Name)
                {
                    case (SensorType.Load, "CPU Total"):                    hardwarereading.CpuLoad = sensor.Value; break;
                    case (SensorType.Temperature, "CPU Package"):           hardwarereading.CpuTemp = sensor.Value; break;
                    case (SensorType.Data, "Memory Used"):                  hardwarereading.RamUsedGb = sensor.Value; break;
                    case (SensorType.Data, "Memory Available"):             hardwarereading.RamFreeGb = sensor.Value; break;
                    case (SensorType.Load, "D3D 3D"):                       hardwarereading.GpuLoad = sensor.Value; break;
                    case (SensorType.SmallData, "D3D Shared Memory Used"):  hardwarereading.VramUsedMb = sensor.Value; break;
                    case (SensorType.SmallData, "D3D Shared Memory Total"): hardwarereading.VramTotalMb = sensor.Value; break;
                }
            }
        }
        return hardwarereading;
    }

    public void Dispose() => _computer.Close();
}
