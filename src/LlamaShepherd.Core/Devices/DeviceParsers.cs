using System.Globalization;
using System.Text.RegularExpressions;

namespace LlamaShepherd.Core.Devices;

/// <summary>Parsers of the tool outputs and system files that describe the devices.</summary>
public static partial class DeviceParsers
{
    [GeneratedRegex(@"^\s+(\S+): (.+) \((\d+) MiB, (\d+) MiB free\)\s*$", RegexOptions.Multiline)]
    private static partial Regex ListedDevice();

    [GeneratedRegex(@"using device (\S+) \(.*\) \(([0-9a-fA-F]{4,}:[0-9a-fA-F]{2}:[0-9a-fA-F]{2}\.[0-7])\)")]
    private static partial Regex UsedDevice();

    /// <summary><c>llama-server --list-devices</c>.</summary>
    public static IReadOnlyList<GpuDevice> ParseDeviceList(string output) =>
        [.. ListedDevice().Matches(output).Select(m => new GpuDevice(m.Groups[1].Value, m.Groups[2].Value,
            int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture),
            int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture)))];

    /// <summary>
    /// Device → PCI address from the verbose log of llama-fit-params. Other sources (vulkaninfo, sysfs) list the
    /// cards in another order, and two cards of one type have the same name.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ParsePciAddresses(string log)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match match in UsedDevice().Matches(log))
            result[match.Groups[1].Value] = match.Groups[2].Value.ToLowerInvariant();
        return result;
    }

    /// <summary>Names of the integrated GPUs in <c>vulkaninfo --summary</c>.</summary>
    public static IReadOnlySet<string> ParseIntegratedNames(string summary)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var integrated = false;
        foreach (var line in summary.Split('\n'))
        {
            var parts = line.Split('=', 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2)
                continue;
            if (parts[0] == "deviceType")
                integrated = parts[1] == "PHYSICAL_DEVICE_TYPE_INTEGRATED_GPU";
            else if (parts[0] == "deviceName" && integrated)
                names.Add(parts[1]);
        }
        return names;
    }

    /// <summary><c>/proc/meminfo</c>.</summary>
    public static SystemMemory ParseMemInfo(string text)
    {
        return new SystemMemory(Read("MemTotal:"), Read("MemAvailable:"));

        int Read(string key)
        {
            foreach (var line in text.Split('\n'))
            {
                if (line.StartsWith(key, StringComparison.Ordinal))
                {
                    var number = line[key.Length..].Trim().Split(' ')[0];
                    return long.TryParse(number, CultureInfo.InvariantCulture, out var kib) ? (int)(kib / 1024) : 0;
                }
            }
            return 0;
        }
    }
}
