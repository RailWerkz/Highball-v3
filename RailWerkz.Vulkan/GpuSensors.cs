using System.Runtime.InteropServices;
using RailWerkz.Core.Logging;

namespace RailWerkz.Vulkan;

/// The GPU's own sensors, read through NVIDIA's management library (nvml.dll, installed with the driver): how busy it is, how hot,
/// its clock and the power it draws, and its fan. Only an NVIDIA GPU has them; the one the game runs on, matched by name (else the
/// first). Opened the first time it's asked; none where there's no library or no such GPU.
public static unsafe class GpuSensors
{
    /// A reading: load (percent), temperature and the one it slows itself down at (°C), graphics clock (MHz), power drawn and its
    /// limit (watts), fan (percent of its top speed). A figure the GPU doesn't report is -1.
    public readonly record struct Reading(int Load, int Temperature, int SlowdownTemperature, int Clock, float Power, float PowerLimit, int Fan);

    private const int Success = 0, TemperatureGpu = 0, ThresholdSlowdown = 1, ClockGraphics = 0;

    private static delegate* unmanaged<uint, nint*, int> _handleByIndex;
    private static delegate* unmanaged<nint, Utilization*, int> _utilization;
    private static delegate* unmanaged<nint, int, uint*, int> _temperature;
    private static delegate* unmanaged<nint, int, uint*, int> _temperatureThreshold;
    private static delegate* unmanaged<nint, int, uint*, int> _clock;
    private static delegate* unmanaged<nint, uint*, int> _power;
    private static delegate* unmanaged<nint, uint*, int> _powerLimit;
    private static delegate* unmanaged<nint, uint*, int> _fan;
    private static nint _device;
    private static bool? _available;

    /// Whether the sensors can be read here.
    public static bool Available => _available ??= Open();

    private static bool Open()
    {
        if (!NativeLibrary.TryLoad("nvml.dll", out var library)
            && !NativeLibrary.TryLoad(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvml.dll"), out library))
            return false;
        try
        {
            nint Export(string name) => NativeLibrary.GetExport(library, name);
            var init = (delegate* unmanaged<int>)Export("nvmlInit_v2");
            var count = (delegate* unmanaged<uint*, int>)Export("nvmlDeviceGetCount_v2");
            var name = (delegate* unmanaged<nint, byte*, uint, int>)Export("nvmlDeviceGetName");
            _handleByIndex = (delegate* unmanaged<uint, nint*, int>)Export("nvmlDeviceGetHandleByIndex_v2");
            _utilization = (delegate* unmanaged<nint, Utilization*, int>)Export("nvmlDeviceGetUtilizationRates");
            _temperature = (delegate* unmanaged<nint, int, uint*, int>)Export("nvmlDeviceGetTemperature");
            _temperatureThreshold = (delegate* unmanaged<nint, int, uint*, int>)Export("nvmlDeviceGetTemperatureThreshold");
            _clock = (delegate* unmanaged<nint, int, uint*, int>)Export("nvmlDeviceGetClockInfo");
            _power = (delegate* unmanaged<nint, uint*, int>)Export("nvmlDeviceGetPowerUsage");
            _powerLimit = (delegate* unmanaged<nint, uint*, int>)Export("nvmlDeviceGetEnforcedPowerLimit");
            _fan = (delegate* unmanaged<nint, uint*, int>)Export("nvmlDeviceGetFanSpeed");
            if (init() != Success)
                return false;

            uint devices;
            if (count(&devices) != Success || devices == 0)
                return false;
            // (The GPU the game runs on, by its name, where there's more than one.)
            var buffer = stackalloc byte[96];
            for (var k = 0u; k < devices; k++)
            {
                nint device;
                if (_handleByIndex(k, &device) != Success)
                    continue;
                if (_device == 0)
                    _device = device;
                if (name(device, buffer, 96) == Success && string.Equals(Marshal.PtrToStringUTF8((nint)buffer), Gpu.Name, StringComparison.OrdinalIgnoreCase))
                {
                    _device = device;
                    break;
                }
            }

            return _device != 0;
        }
        catch (EntryPointNotFoundException e)
        {
            Log.Warn($"GPU sensors: {e.Message}");
            return false;
        }
    }

    /// The sensors now, or none where they can't be read.
    public static Reading? Read()
    {
        if (!Available)
            return null;
        Utilization utilization;
        uint temperature, slowdown, clock, power, limit, fan;
        return new Reading(
            _utilization(_device, &utilization) == Success ? (int)utilization.Gpu : -1,
            _temperature(_device, TemperatureGpu, &temperature) == Success ? (int)temperature : -1,
            _temperatureThreshold(_device, ThresholdSlowdown, &slowdown) == Success ? (int)slowdown : -1,
            _clock(_device, ClockGraphics, &clock) == Success ? (int)clock : -1,
            _power(_device, &power) == Success ? power / 1000f : -1f,
            _powerLimit(_device, &limit) == Success ? limit / 1000f : -1f,
            _fan(_device, &fan) == Success ? (int)fan : -1);
    }

    /// nvmlUtilization_t.
    [StructLayout(LayoutKind.Sequential)]
    private struct Utilization
    {
        public uint Gpu;
        public uint Memory;
    }
}
