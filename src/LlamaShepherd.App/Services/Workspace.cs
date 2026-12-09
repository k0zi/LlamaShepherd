using LlamaShepherd.App.Resources;
using LlamaShepherd.Core.Devices;
using LlamaShepherd.Core.Gguf;
using LlamaShepherd.Core.Launch;
using LlamaShepherd.Core.Models;
using LlamaShepherd.Core.Runtime;
using LlamaShepherd.Core.Settings;

namespace LlamaShepherd.App.Services;

/// <summary>A server cannot be started with these settings; the message tells why.</summary>
public sealed class LaunchException(string message) : Exception(message);

/// <summary>What all pages share: the models, the devices and the installations of the engines.</summary>
public sealed class Workspace(SettingsStore settings, DeviceService devices, BuildGate gate, RadConversion conversion)
{
    public SettingsStore Settings => settings;

    public RadConversion Conversion => conversion;

    // Models that were asked for the device addresses: one that cannot be loaded is not tried again and again.
    private readonly HashSet<string> _asked = [];

    public LlamaInstallation Llama => LlamaInstallation.Locate(settings.Current.LlamaDirectory);

    public RadianceInstallation Radiance => RadianceInstallation.Locate(settings.Current.RadianceDirectory);

    public IEngineInstallation Installation(string engine) => engine == Engine.Radiance ? Radiance : Llama;

    /// <summary>The binaries of llama.cpp are being built, so the devices cannot be asked and nothing measured.</summary>
    public bool IsBuilding => IsBuildingEngine(Engine.LlamaCpp);

    /// <summary>The binaries of the engine are being built, so it cannot be started.</summary>
    public bool IsBuildingEngine(string engine) => gate.IsBuilding(Installation(engine).BinDirectory);

    public IReadOnlyList<ModelEntry> Models { get; private set; } = [];

    public HardwareSnapshot Hardware { get; private set; } = HardwareSnapshot.Empty;

    /// <summary>Raised on the UI thread.</summary>
    public event EventHandler? ModelsChanged;

    public event EventHandler? HardwareChanged;

    public async Task ReloadModelsAsync()
    {
        var current = settings.Current;
        Models = await ModelCatalog.ScanAsync(current.ModelDirectories, current.IncludeSubdirectories);
        ModelsChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task RefreshHardwareAsync()
    {
        if (IsBuilding)
            return; // the binaries come and go
        var snapshot = await devices.QueryAsync(Llama, CancellationToken.None);
        if (snapshot.Devices.Any(d => d.PciAddress is null)
            && Models.Where(m => m.Kind == ModelKind.Model && !_asked.Contains(m.Path)).MinBy(m => m.SizeBytes) is { } model)
        {
            _asked.Add(model.Path);
            await devices.ResolvePciAddressesAsync(Llama, model.Path, snapshot.Devices, CancellationToken.None);
            snapshot = await devices.QueryAsync(Llama, CancellationToken.None);
        }
        Hardware = snapshot;
        HardwareChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ResetDevices()
    {
        _asked.Clear();
        devices.Reset();
    }

    /// <summary>How the profile is started with its engine.</summary>
    /// <exception cref="LaunchException" />
    public ServerLaunch CreateLaunch(LaunchProfile profile)
    {
        if (!profile.IsRadiance)
            return ServerLaunch.LlamaCpp(Llama, profile);

        var current = settings.Current;
        var selected = profile.Devices.Select(id => Hardware.Devices.FirstOrDefault(d => d.Id == id)).ToList();
        IReadOnlyList<int> cards = [];
        if (Hardware.Devices.Count > 0)
        {
            // Without devices llama.cpp is missing, and radiance takes all cards.
            if (selected.Count == 0)
                throw new LaunchException(Strings.RadianceNoCard);
            if (!RadianceConfig.CardCounts.Contains(selected.Count))
                throw new LaunchException(string.Format(Strings.RadianceCardCount, selected.Count,
                    string.Join(", ", RadianceConfig.CardCounts)));
            cards = HipDevices.Indexes(selected.Select(d => d?.PciAddress), HipDevices.PciAddresses())
                ?? throw new LaunchException(Strings.RadianceNoHipDevice);
        }
        var gpuHeadroom = selected.Any(d => d?.DrivesDisplay == true)
            ? Math.Max(current.GpuReserveMiB, current.DisplayGpuReserveMiB)
            : current.GpuReserveMiB;
        var options = new RadianceOptions(cards, gpuHeadroom, current.HostReserveMiB);
        return ServerLaunch.Radiance(Radiance, profile, options, conversion, NeedsConversion(profile.ModelPath),
            ConfigDirectory());
    }

    /// <summary>The GGUF has quantized tensors, which radiance only serves after a conversion.</summary>
    public bool NeedsConversion(string modelPath)
    {
        if (Models.FirstOrDefault(m => m.Path == modelPath) is { Tensors.Count: > 0 } model)
            return RadConversion.IsNeeded(model.Tensors);
        try
        {
            return RadConversion.IsNeeded(GgufReader.Read(modelPath).Tensors);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return true;
        }
    }

    /// <summary>Where the YAML files of radiance are written: only for this session, when possible.</summary>
    private static string ConfigDirectory()
    {
        var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        return string.IsNullOrEmpty(runtime)
            ? Path.Combine(Path.GetTempPath(), $"llamashepherd-{Environment.UserName}")
            : Path.Combine(runtime, "llamashepherd");
    }
}
