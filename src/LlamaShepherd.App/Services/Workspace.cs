using LlamaShepherd.Core.Devices;
using LlamaShepherd.Core.Launch;
using LlamaShepherd.Core.Models;
using LlamaShepherd.Core.Settings;

namespace LlamaShepherd.App.Services;

/// <summary>What all pages share: the models, the devices and the llama.cpp installation.</summary>
public sealed class Workspace(SettingsStore settings, DeviceService devices, BuildGate gate)
{
    public SettingsStore Settings => settings;

    // Models that were asked for the device addresses: one that cannot be loaded is not tried again and again.
    private readonly HashSet<string> _asked = [];

    public LlamaInstallation Llama => LlamaInstallation.Locate(settings.Current.LlamaDirectory);

    /// <summary>The binaries are being built, so nothing can be started or measured.</summary>
    public bool IsBuilding => gate.Directory is { } directory && directory == Llama.BinDirectory;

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
}
