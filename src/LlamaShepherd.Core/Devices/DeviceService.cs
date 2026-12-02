using LlamaShepherd.Core.Launch;

namespace LlamaShepherd.Core.Devices;

/// <summary>The devices llama.cpp can use and the memory they have now.</summary>
/// <param name="sysfs">Where the PCI devices are.</param>
public sealed class DeviceService(IToolRunner tools, string sysfs = "/sys/bus/pci/devices")
{
    private const string VulkanInfo = "/usr/bin/vulkaninfo";

    private IReadOnlyList<GpuDevice> _devices = [];

    private IReadOnlyDictionary<string, string> _pciAddresses = new Dictionary<string, string>();
    private IReadOnlySet<string>? _integratedNames;

    public async Task<HardwareSnapshot> QueryAsync(LlamaInstallation llama, CancellationToken cancellationToken)
    {
        var memory = DeviceParsers.ParseMemInfo(
            await File.ReadAllTextAsync("/proc/meminfo", cancellationToken).ConfigureAwait(false));
        if (!llama.HasServer)
            return new HardwareSnapshot([], memory);

        // Asking the driver is enough for the free memory; llama-server would open all GPUs each time.
        if (_devices.Count > 0 && _devices.Select(Refresh).ToList() is var refreshed && refreshed.All(d => d is not null))
            return new HardwareSnapshot([.. refreshed.OfType<GpuDevice>()], memory);

        var result = await tools.RunAsync(llama.Server, ["--list-devices"], cancellationToken).ConfigureAwait(false);
        _integratedNames ??= await ReadIntegratedNamesAsync(cancellationToken).ConfigureAwait(false);
        var devices = DeviceParsers.ParseDeviceList(result.StandardOutput + "\n" + result.StandardError)
            .Select(Complete)
            .ToList();
        _devices = devices;
        return new HardwareSnapshot(devices, memory);
    }

    /// <summary>
    /// Finds the PCI addresses of the devices. Needs a loadable model, but allocates nothing; the result is kept for
    /// the following queries.
    /// </summary>
    public async Task ResolvePciAddressesAsync(LlamaInstallation llama, string modelPath,
        IReadOnlyCollection<GpuDevice> devices, CancellationToken cancellationToken)
    {
        if (_pciAddresses.Count > 0 || devices.Count == 0 || !llama.HasFitParams)
            return;
        var result = await tools.RunAsync(llama.FitParams,
            ["--model", modelPath, "--ctx-size", "512", "--device", string.Join(',', devices.Select(d => d.Id)),
                "--fit-print", "on", "--log-verbosity", "5"],
            cancellationToken).ConfigureAwait(false);
        _pciAddresses = DeviceParsers.ParsePciAddresses(result.StandardError + "\n" + result.StandardOutput);
        _devices = [.. _devices.Select(Complete)];
    }

    /// <summary>Forgets what is cached, after another llama.cpp directory was chosen.</summary>
    public void Reset()
    {
        _pciAddresses = new Dictionary<string, string>();
        _devices = [];
    }

    /// <summary>The device with the memory that is free now; <c>null</c> when the driver does not tell.</summary>
    private GpuDevice? Refresh(GpuDevice device)
    {
        if (device.PciAddress is not { } pci || ReadMiB(pci, "mem_info_vram_used") is not { } used)
            return null;
        if (device.IsIntegrated)
        {
            if (ReadMiB(pci, "mem_info_gtt_used") is not { } shared)
                return null;
            used += shared;
        }
        return device with { FreeMiB = Math.Max(0, device.TotalMiB - used), DrivesDisplay = HasConnectedDisplay(pci) };
    }

    private int? ReadMiB(string pciAddress, string name)
    {
        try
        {
            var path = Path.Combine(sysfs, pciAddress, name);
            return File.Exists(path) && long.TryParse(File.ReadAllText(path).Trim(), out var bytes)
                ? (int)(bytes / (1024 * 1024))
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private GpuDevice Complete(GpuDevice device)
    {
        var pci = _pciAddresses.GetValueOrDefault(device.Id);
        return device with
        {
            PciAddress = pci,
            IsIntegrated = _integratedNames!.Contains(device.Name) || (pci is not null && SharesSystemMemory(pci, device)),
            DrivesDisplay = pci is not null && HasConnectedDisplay(pci),
        };
    }

    private async Task<IReadOnlySet<string>> ReadIntegratedNamesAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(VulkanInfo))
            return new HashSet<string>();
        var result = await tools.RunAsync(VulkanInfo, ["--summary"], cancellationToken).ConfigureAwait(false);
        return DeviceParsers.ParseIntegratedNames(result.StandardOutput);
    }

    // The amdgpu driver reports the dedicated memory alone; Vulkan adds the shared memory of an integrated GPU.
    private bool SharesSystemMemory(string pciAddress, GpuDevice device) =>
        ReadMiB(pciAddress, "mem_info_vram_total") is { } dedicated && dedicated < device.TotalMiB / 2;

    private bool HasConnectedDisplay(string pciAddress)
    {
        try
        {
            return Directory.EnumerateDirectories(Path.Combine(sysfs, pciAddress, "drm"), "card*")
                .SelectMany(card => Directory.EnumerateDirectories(card, "card*-*"))
                .Select(connector => Path.Combine(connector, "status"))
                .Any(status => File.Exists(status) && File.ReadAllText(status).Trim() == "connected");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
