using System.Globalization;

namespace LlamaShepherd.Core.Runtime;

/// <summary>GPU memory of a process in MiB.</summary>
/// <param name="Vram">Memory of the card.</param>
/// <param name="Shared">System memory the GPU can access: the memory of an integrated GPU, and the host buffers of a
/// card, which are part of the "Host" row of an estimate.</param>
public readonly record struct GpuUsage(double Vram, double Shared)
{
    /// <summary>The part that counts against the memory of the device.</summary>
    public double On(Devices.GpuDevice device) => device.IsIntegrated ? Vram + Shared : Vram;
}

/// <summary>Reads the GPU memory of a process from <c>/proc/&lt;pid&gt;/fdinfo</c>.</summary>
public static class GpuUsageReader
{
    /// <summary>Usage by PCI address.</summary>
    public static IReadOnlyDictionary<string, GpuUsage> Read(int processId)
    {
        var contents = new List<string>();
        try
        {
            foreach (var file in Directory.EnumerateFiles($"/proc/{processId}/fdinfo"))
            {
                try
                {
                    contents.Add(File.ReadAllText(file));
                }
                catch (IOException)
                {
                    // closed meanwhile
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the process is gone
        }
        return Parse(contents);
    }

    /// <summary>Several descriptors can belong to the same client, which is counted once.</summary>
    internal static IReadOnlyDictionary<string, GpuUsage> Parse(IEnumerable<string> contents)
    {
        var clients = new Dictionary<(string Device, string Client), GpuUsage>();
        foreach (var content in contents)
        {
            string? device = null, client = null;
            double vram = 0, shared = 0;
            foreach (var line in content.Split('\n'))
            {
                var parts = line.Split(':', 2, StringSplitOptions.TrimEntries);
                if (parts.Length != 2)
                    continue;
                switch (parts[0])
                {
                    case "drm-pdev":
                        device = parts[1].ToLowerInvariant();
                        break;
                    case "drm-client-id":
                        client = parts[1];
                        break;
                    case "drm-resident-vram":
                        vram = ParseMiB(parts[1]);
                        break;
                    case "drm-resident-gtt":
                        shared = ParseMiB(parts[1]);
                        break;
                }
            }
            if (device is not null && client is not null)
                clients[(device, client)] = new GpuUsage(vram, shared);
        }
        return clients.GroupBy(c => c.Key.Device).ToDictionary(g => g.Key,
            g => new GpuUsage(g.Sum(c => c.Value.Vram), g.Sum(c => c.Value.Shared)));
    }

    private static double ParseMiB(string value)
    {
        var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (!double.TryParse(parts[0], CultureInfo.InvariantCulture, out var number))
            return 0;
        return parts.Length < 2 ? number / (1024 * 1024) : parts[1] switch
        {
            "KiB" => number / 1024,
            "MiB" => number,
            "GiB" => number * 1024,
            _ => number / (1024 * 1024),
        };
    }
}
