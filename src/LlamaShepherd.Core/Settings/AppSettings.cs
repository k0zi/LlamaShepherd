using System.Text.Json.Serialization;
using LlamaShepherd.Core.Launch;

namespace LlamaShepherd.Core.Settings;

public sealed record AppSettings
{
    /// <summary>UI language; <c>null</c> follows the system.</summary>
    public string? Language { get; init; }

    public IReadOnlyList<string> ModelDirectories { get; init; } = [];

    public bool IncludeSubdirectories { get; init; } = true;

    /// <summary>Source tree of llama.cpp (or where it will be downloaded to), or a directory with a finished build.</summary>
    public string LlamaDirectory { get; init; } = "";

    /// <summary>Only read: settings of earlier versions had the directory of the binaries.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LlamaBinDirectory { get; init; }

    /// <summary>When the last search for an update of llama.cpp was made.</summary>
    public DateTimeOffset? LastUpdateCheck { get; init; }

    /// <summary>Source tree of radiance (or where it will be downloaded to), or a directory with a finished build.</summary>
    public string RadianceDirectory { get; init; } = "";

    /// <summary>When the last search for an update of radiance was made.</summary>
    public DateTimeOffset? RadianceLastUpdateCheck { get; init; }

    /// <summary>Memory left free on a graphics card.</summary>
    public int GpuReserveMiB { get; init; } = 512;

    /// <summary>The same for a card that drives a monitor.</summary>
    public int DisplayGpuReserveMiB { get; init; } = 1024;

    /// <summary>System memory left free, also when an integrated GPU uses it.</summary>
    public int HostReserveMiB { get; init; } = 4096;

    /// <summary>Devices selected last.</summary>
    public IReadOnlyList<string>? SelectedDevices { get; init; }

    public string? LastModel { get; init; }

    /// <summary>Settings by model path.</summary>
    public IReadOnlyDictionary<string, LaunchProfile> Profiles { get; init; } =
        new Dictionary<string, LaunchProfile>();
}
