namespace LlamaShepherd.Core.Devices;

/// <param name="Id">Name for <c>--device</c>, e.g. "Vulkan0".</param>
/// <param name="PciAddress">E.g. "0000:05:00.0"; <c>null</c> until it is known.</param>
/// <param name="IsIntegrated">Uses the system memory.</param>
/// <param name="DrivesDisplay">A monitor is connected.</param>
public sealed record GpuDevice(string Id, string Name, int TotalMiB, int FreeMiB, string? PciAddress = null,
    bool IsIntegrated = false, bool DrivesDisplay = false);

/// <summary>System memory in MiB.</summary>
public sealed record SystemMemory(int TotalMiB, int AvailableMiB);

public sealed record HardwareSnapshot(IReadOnlyList<GpuDevice> Devices, SystemMemory Memory)
{
    public static HardwareSnapshot Empty { get; } = new([], new SystemMemory(0, 0));
}
