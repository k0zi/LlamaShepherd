using System.Net;
using System.Net.NetworkInformation;
using LlamaShepherd.Core.Devices;
using LlamaShepherd.Core.Estimation;
using LlamaShepherd.Core.Launch;

namespace LlamaShepherd.Core.Runtime;

/// <summary>The servers started by this application.</summary>
/// <param name="gate">Keeps servers from being started while they are built.</param>
public sealed class InstanceManager(BuildGate? gate = null) : IAsyncDisposable
{
    private readonly ProcessSpawner _spawner = new();
    private readonly Lock _lock = new();
    private readonly List<ServerInstance> _instances = [];

    public IReadOnlyList<ServerInstance> Instances
    {
        get
        {
            lock (_lock)
                return [.. _instances];
        }
    }

    public IReadOnlyList<ServerInstance> Running => [.. Instances.Where(i => i.IsRunning)];

    /// <summary>Raised on any thread, when an instance is added, removed or changes its state.</summary>
    public event EventHandler? Changed;

    public Task<ServerInstance> StartAsync(LaunchProfile profile, string modelName, LlamaInstallation llama,
        MemoryEstimate estimate) =>
        StartAsync(profile, modelName, llama,
            estimate.Devices.Append(estimate.Host).OfType<DeviceNeed>().ToDictionary(d => d.Device, d => d.Needed));

    /// <param name="predicted">Estimated MiB per device.</param>
    /// <exception cref="BuildInProgressException" />
    public async Task<ServerInstance> StartAsync(LaunchProfile profile, string modelName, LlamaInstallation llama,
        IReadOnlyDictionary<string, double> predicted)
    {
        using var use = gate?.Use(llama.Server);
        var instance = new ServerInstance(profile, modelName, llama, predicted);
        instance.StateChanged += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        lock (_lock)
            _instances.Add(instance);
        Changed?.Invoke(this, EventArgs.Empty);
        await instance.StartAsync(_spawner).ConfigureAwait(false);
        return instance;
    }

    public void Remove(ServerInstance instance)
    {
        if (instance.IsRunning)
            return;
        lock (_lock)
            _instances.Remove(instance);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public Task StopAllAsync() => Task.WhenAll(Running.Select(i => i.StopAsync()));

    /// <summary>
    /// What instances that are still loading will take beyond what they already have: the free memory reported by the
    /// devices does not show it yet.
    /// </summary>
    public IReadOnlyDictionary<string, double> PendingMemory(IReadOnlyList<GpuDevice> devices)
    {
        var pending = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var instance in Instances.Where(i => i.State is InstanceState.Starting or InstanceState.Loading))
        {
            var used = instance.ProcessId is { } pid ? GpuUsageReader.Read(pid) : new Dictionary<string, GpuUsage>();
            foreach (var (device, predicted) in instance.Predicted)
            {
                var current = devices.FirstOrDefault(d => d.Id == device) is { PciAddress: { } pci } gpu
                    ? used.GetValueOrDefault(pci).On(gpu)
                    : 0;
                pending[device] = pending.GetValueOrDefault(device) + Math.Max(0, predicted - current);
            }
        }
        return pending;
    }

    /// <summary>The first port from <paramref name="preferred"/> that neither a server here nor anyone else uses.</summary>
    public int FindFreePort(int preferred)
    {
        var used = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Select(e => e.Port)
            .Concat(Running.Select(i => i.Profile.Port))
            .ToHashSet();
        for (var port = Math.Max(1, preferred); port <= IPEndPoint.MaxPort; port++)
        {
            if (!used.Contains(port))
                return port;
        }
        return preferred;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAllAsync().ConfigureAwait(false);
        _spawner.Dispose();
    }
}
