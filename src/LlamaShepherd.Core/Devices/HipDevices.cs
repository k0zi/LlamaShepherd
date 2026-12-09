using System.Globalization;

namespace LlamaShepherd.Core.Devices;

/// <summary>
/// The order in which HIP (and so radiance's <c>cards</c>) numbers the GPUs: that of the GPU nodes of the KFD topology.
/// </summary>
public static class HipDevices
{
    public const string Topology = "/sys/class/kfd/kfd/topology/nodes";

    /// <summary>The PCI addresses of the GPUs, e.g. "0000:05:00.0", in HIP order; empty without the driver.</summary>
    public static IReadOnlyList<string> PciAddresses(string topology = Topology)
    {
        if (!Directory.Exists(topology))
            return [];
        var result = new List<string>();
        var nodes = Directory.EnumerateDirectories(topology)
            .Select(d => (Path: d, Number: int.TryParse(Path.GetFileName(d), out var n) ? n : -1))
            .Where(n => n.Number >= 0)
            .OrderBy(n => n.Number);
        foreach (var node in nodes)
        {
            try
            {
                if (ParseNode(File.ReadAllText(Path.Combine(node.Path, "properties"))) is { } address)
                    result.Add(address);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // a node without properties is no GPU that HIP can use
            }
        }
        return result;
    }

    /// <summary>The HIP indexes of devices given by their PCI addresses; <c>null</c> when one is not found.</summary>
    public static IReadOnlyList<int>? Indexes(IEnumerable<string?> pciAddresses, IReadOnlyList<string> order)
    {
        var result = new List<int>();
        foreach (var address in pciAddresses)
        {
            var index = Enumerable.Range(0, order.Count)
                .FirstOrDefault(i => order[i].Equals(address, StringComparison.OrdinalIgnoreCase), -1);
            if (index < 0)
                return null;
            result.Add(index);
        }
        return result;
    }

    /// <returns>The PCI address of a GPU node; <c>null</c> for a CPU node.</returns>
    internal static string? ParseNode(string properties)
    {
        long simds = 0, location = 0, domain = 0;
        foreach (var line in properties.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split(' ', 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || !long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
                continue;
            switch (parts[0])
            {
                case "simd_count": simds = value; break;
                case "location_id": location = value; break;
                case "domain": domain = value; break;
            }
        }
        if (simds == 0)
            return null;
        return string.Create(CultureInfo.InvariantCulture,
            $"{domain:x4}:{(location >> 8) & 0xff:x2}:{(location >> 3) & 0x1f:x2}.{location & 0x7:x1}");
    }
}
