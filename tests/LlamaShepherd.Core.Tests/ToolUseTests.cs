using LlamaShepherd.Core.Devices;
using LlamaShepherd.Core.Estimation;
using LlamaShepherd.Core.Launch;

namespace LlamaShepherd.Core.Tests;

/// <summary>How often, and how, the tools that open the GPU drivers are run.</summary>
public sealed class ToolUseTests : IDisposable
{
    private const string Pci = "0000:05:00.0";

    private readonly string _directory = Directory.CreateTempSubdirectory("llamashepherd").FullName;
    private readonly LlamaInstallation _llama;

    public ToolUseTests()
    {
        _llama = new LlamaInstallation(Path.Combine(_directory, "bin"));
        Directory.CreateDirectory(_llama.BinDirectory);
        File.WriteAllText(_llama.Server, "");
        File.WriteAllText(_llama.FitParams, "");
        Directory.CreateDirectory(Path.Combine(_directory, Pci));
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task Free_memory_is_read_from_the_driver_once_the_devices_are_known()
    {
        var tools = new FakeTools();
        var service = new DeviceService(tools, _directory);
        var devices = (await service.QueryAsync(_llama, default)).Devices;
        await service.ResolvePciAddressesAsync(_llama, "model.gguf", devices, default);
        WriteUsed(1304);

        var runs = tools.Runs;
        var device = Assert.Single((await service.QueryAsync(_llama, default)).Devices);
        Assert.Equal(runs, tools.Runs);
        Assert.Equal(Pci, device.PciAddress);
        Assert.Equal(15000, device.FreeMiB);

        WriteUsed(304);
        Assert.Equal(16000, (await service.QueryAsync(_llama, default)).Devices[0].FreeMiB);
    }

    [Fact]
    public async Task Without_the_driver_files_llama_is_asked_again()
    {
        var tools = new FakeTools();
        var service = new DeviceService(tools, _directory);
        var devices = (await service.QueryAsync(_llama, default)).Devices;
        await service.ResolvePciAddressesAsync(_llama, "model.gguf", devices, default);
        var runs = tools.Runs;
        Assert.Equal(16240, (await service.QueryAsync(_llama, default)).Devices[0].FreeMiB);
        Assert.Equal(runs + 1, tools.Runs);
    }

    [Fact]
    public async Task A_measurement_that_is_no_longer_needed_still_finishes()
    {
        var tools = new FakeTools { Gate = new TaskCompletionSource() };
        var runner = new FitParamsRunner(tools, () => _llama);
        var profile = new LaunchProfile { ModelPath = "model.gguf", Devices = ["Vulkan0"] };
        using var cancellation = new CancellationTokenSource();

        var measurement = runner.MeasureAsync(profile, cancellation.Token);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => measurement);
        Assert.False(tools.WasCancelled);

        tools.Gate.SetResult();
        await runner.MeasureAsync(profile, default); // needs a slot: the first one was released
        await runner.MeasureAsync(profile, default);
        Assert.InRange(tools.Runs, 1, 2);
    }

    private void WriteUsed(long mib) =>
        File.WriteAllText(Path.Combine(_directory, Pci, "mem_info_vram_used"), (mib * 1024 * 1024) + "\n");

    private sealed class FakeTools : IToolRunner
    {
        public int Runs { get; private set; }

        public bool WasCancelled { get; private set; }

        public TaskCompletionSource? Gate { get; init; }

        public async Task<ToolResult> RunAsync(string fileName, IReadOnlyList<string> arguments,
            CancellationToken cancellationToken)
        {
            Runs++;
            using var registration = cancellationToken.Register(() => WasCancelled = true);
            if (Gate is not null)
                await Gate.Task;
            if (arguments.Contains("--list-devices"))
                return new ToolResult(0, "  Vulkan0: GPU (16304 MiB, 16240 MiB free)\n", "");
            return new ToolResult(0, "Vulkan0 100 10 5\nHost 1 0 1\n",
                $"llama_prepare_model_devices: using device Vulkan0 (GPU) ({Pci}) - 16240 MiB free\n");
        }
    }
}
