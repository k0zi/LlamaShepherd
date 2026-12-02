using LlamaShepherd.Core.Devices;

namespace LlamaShepherd.Core.Estimation;

/// <summary>
/// Memory that several consumers share: each graphics card is a pool of its own; the system memory is one, together
/// with the integrated GPUs that use it.
/// </summary>
/// <param name="Free">Available now.</param>
/// <param name="Budget"><paramref name="Free"/> without the reserve.</param>
public sealed record MemoryPool(IReadOnlyList<string> Members, double Free, double Budget, bool IsSystem)
{
    public bool Contains(string device) => Members.Contains(device);
}

public static class MemoryPools
{
    public static IReadOnlyList<MemoryPool> Build(EstimateRequest request)
    {
        var settings = request.Settings;
        var selected = request.Profile.Devices
            .Select(id => request.Hardware.Devices.FirstOrDefault(d => d.Id == id))
            .OfType<GpuDevice>()
            .ToList();

        var pools = new List<MemoryPool>();
        foreach (var device in selected.Where(d => !d.IsIntegrated))
        {
            var free = Math.Max(0, device.FreeMiB - Pending(device.Id));
            var reserve = device.DrivesDisplay ? settings.DisplayGpuReserveMiB : settings.GpuReserveMiB;
            pools.Add(new MemoryPool([device.Id], free, Math.Max(0, free - reserve), false));
        }

        var shared = selected.Where(d => d.IsIntegrated).ToList();
        var pending = Pending(FitReport.HostName)
            + request.Hardware.Devices.Where(d => d.IsIntegrated).Sum(d => Pending(d.Id));
        double available = request.Hardware.Memory.AvailableMiB;
        if (shared.Count > 0)
            available = Math.Min(available, shared.Sum(d => (double)d.FreeMiB));
        available = Math.Max(0, available - pending);
        pools.Add(new MemoryPool([.. shared.Select(d => d.Id), FitReport.HostName], available,
            Math.Max(0, available - settings.HostReserveMiB), true));
        return pools;

        double Pending(string device) => request.Pending.GetValueOrDefault(device);
    }
}
