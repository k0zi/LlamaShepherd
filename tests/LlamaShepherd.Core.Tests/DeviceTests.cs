using LlamaShepherd.Core.Devices;
using LlamaShepherd.Core.Runtime;

namespace LlamaShepherd.Core.Tests;

public sealed class DeviceTests
{
    [Fact]
    public void Parses_the_device_list()
    {
        var devices = DeviceParsers.ParseDeviceList("""
            WARNING: radv is not a conformant Vulkan implementation, testing use only.
            Available devices:
              Vulkan0: AMD Radeon RX 9060 XT (RADV GFX1200) (16304 MiB, 16240 MiB free)
              Vulkan2: AMD Radeon 890M Graphics (RADV STRIX1) (102912 MiB, 78411 MiB free)
            """);

        Assert.Equal(2, devices.Count);
        Assert.Equal(new GpuDevice("Vulkan0", "AMD Radeon RX 9060 XT (RADV GFX1200)", 16304, 16240), devices[0]);
        Assert.Equal(78411, devices[1].FreeMiB);
    }

    [Fact]
    public void Parses_pci_addresses()
    {
        var map = DeviceParsers.ParsePciAddresses("""
            0.00.162.407 D llama_prepare_model_devices: using device Vulkan0 (AMD Radeon RX 9060 XT (RADV GFX1200)) (0000:05:00.0) - 16240 MiB free
            0.00.162.697 D llama_prepare_model_devices: using device Vulkan1 (AMD Radeon RX 9060 XT (RADV GFX1200)) (0000:65:00.0) - 15192 MiB free
            """);
        Assert.Equal("0000:05:00.0", map["Vulkan0"]);
        Assert.Equal("0000:65:00.0", map["Vulkan1"]);
    }

    [Fact]
    public void Finds_the_integrated_gpu()
    {
        var names = DeviceParsers.ParseIntegratedNames("""
            	deviceType         = PHYSICAL_DEVICE_TYPE_DISCRETE_GPU
            	deviceName         = Card
            	deviceType         = PHYSICAL_DEVICE_TYPE_INTEGRATED_GPU
            	deviceName         = AMD Radeon 890M Graphics (RADV STRIX1)
            """);
        Assert.Equal(["AMD Radeon 890M Graphics (RADV STRIX1)"], names);
    }

    [Fact]
    public void Parses_meminfo() =>
        Assert.Equal(new SystemMemory(125000, 81920),
            DeviceParsers.ParseMemInfo("MemTotal:       128000000 kB\nMemFree: 1 kB\nMemAvailable:   83886080 kB\n"));

    [Fact]
    public void Gpu_usage_counts_a_client_once()
    {
        const string first = "drm-pdev:\t0000:05:00.0\ndrm-client-id:\t7\ndrm-resident-vram:\t1048576 KiB\ndrm-resident-gtt:\t10240 KiB\n";
        const string other = "drm-pdev:\t0000:65:00.0\ndrm-client-id:\t8\ndrm-resident-vram:\t2048 KiB\n";
        var usage = GpuUsageReader.Parse([first, first, other, "pos:\t0\n"]);
        Assert.Equal(new GpuUsage(1024, 10), usage["0000:05:00.0"]);
        Assert.Equal(2, usage["0000:65:00.0"].Vram);
        // The host buffers of a card are not on it.
        Assert.Equal(1024, usage["0000:05:00.0"].On(new GpuDevice("V0", "", 1, 1)));
        Assert.Equal(1034, usage["0000:05:00.0"].On(new GpuDevice("V0", "", 1, 1, IsIntegrated: true)));
    }
}
