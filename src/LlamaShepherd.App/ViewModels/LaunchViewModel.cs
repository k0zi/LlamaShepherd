using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KD.Avalonia.Rice.Notifications;
using LlamaShepherd.App.Resources;
using LlamaShepherd.App.Services;
using LlamaShepherd.Core.Estimation;
using LlamaShepherd.Core.Launch;
using LlamaShepherd.Core.Models;
using LlamaShepherd.Core.Runtime;

namespace LlamaShepherd.App.ViewModels;

/// <summary>Choose a model, the devices and the settings, see whether it fits, and start it.</summary>
public sealed partial class LaunchViewModel : ObservableObject
{
    private static readonly TimeSpan EstimateDelay = TimeSpan.FromMilliseconds(400);

    /// <summary>A change of the free memory below this does not matter to the estimate.</summary>
    private const int SignificantMiB = 64;

    private readonly Workspace _workspace;
    private readonly MemoryEstimator _estimator;
    private readonly InstanceManager _instances;
    private readonly IDialogService _dialogs;
    private List<ModelItemViewModel> _allModels = [];
    private CancellationTokenSource? _estimateCancellation;
    private CancellationTokenSource? _badgeCancellation;
    private string _badgeKey = "";
    private IReadOnlyList<int> _estimatedFree = [];
    private bool _selectingDevices;
    private bool _manualSplitShown;

    public LaunchViewModel(Workspace workspace, MemoryEstimator estimator, InstanceManager instances,
        IDialogService dialogs, BuildGate gate)
    {
        _workspace = workspace;
        _estimator = estimator;
        _instances = instances;
        _dialogs = dialogs;
        Editor.Changed += (_, _) => OnEditorChanged();
        Editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(ProfileEditorViewModel.Engine))
                return;
            IsBuilding = _workspace.IsBuildingEngine(Editor.Engine);
            OnPropertyChanged(nameof(IsRadiance));
            OnPropertyChanged(nameof(IsManualSplit));
        };
        workspace.ModelsChanged += (_, _) => ShowModels();
        workspace.HardwareChanged += (_, _) => ShowHardware();
        gate.Changed += (_, _) => Dispatcher.UIThread.Post(() => IsBuilding = _workspace.IsBuildingEngine(Editor.Engine));
        instances.Changed += (_, _) => Dispatcher.UIThread.Post(() => ScheduleEstimate());
    }

    public ProfileEditorViewModel Editor { get; } = new();

    public ObservableCollection<ModelItemViewModel> Models { get; } = [];

    public ObservableCollection<GpuItemViewModel> Gpus { get; } = [];

    /// <summary>An instance was started; the main window shows the list then.</summary>
    public event EventHandler? Started;

    [ObservableProperty] private string _searchText = "";

    [ObservableProperty] private bool _showCompanions;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasModel), nameof(ModelTitle), nameof(ModelDetails))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private ModelItemViewModel? _selectedModel;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEstimate))]
    private EstimateViewModel? _estimate;

    [ObservableProperty] private bool _isEstimating;

    /// <summary>The engine of the model is being built.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private bool _isBuilding;

    [ObservableProperty] private string _commandPreview = "";

    [ObservableProperty] private string _availableMemoryText = "";

    /// <summary>Why radiance cannot start with these settings.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRadianceError))]
    private string _radianceError = "";

    /// <summary>What happens to the model at the start with radiance.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRadianceNote))]
    private string _radianceNote = "";

    /// <summary>The model is started with radiance, which is not estimated.</summary>
    public bool IsRadiance => Editor.IsRadiance;

    public bool HasRadianceError => RadianceError.Length > 0;

    public bool HasRadianceNote => RadianceNote.Length > 0;

    public bool HasModel => SelectedModel is not null;

    public bool HasEstimate => Estimate is not null;

    public bool HasModels => _allModels.Count > 0;

    public bool HasGpus => Gpus.Count > 0;

    public string ModelTitle => SelectedModel?.Name ?? "";

    public string ModelDetails => SelectedModel?.Details ?? "";

    /// <summary>More than one device, so the layers are divided.</summary>
    public bool CanSplit => Gpus.Count(g => g.IsSelected) > 1;

    public bool IsManualSplit => CanSplit && !Editor.AutomaticSplit && !Editor.IsRadiance;

    // ---- Models ----

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnShowCompanionsChanged(bool value) => ApplyFilter();

    private void ShowModels()
    {
        _allModels = [.. _workspace.Models.Select(m => new ModelItemViewModel(m))];
        _badgeKey = "";
        OnPropertyChanged(nameof(HasModels));
        ApplyFilter();
        var last = SelectedModel?.Entry.Path ?? _workspace.Settings.Current.LastModel;
        SelectedModel = Models.FirstOrDefault(m => m.Entry.Path == last)
            ?? Models.FirstOrDefault(m => m.Entry.Kind == ModelKind.Model);
        UpdateBadges();
    }

    private void ApplyFilter()
    {
        var selected = SelectedModel;
        var words = SearchText.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var visible = _allModels.Where(m =>
            (ShowCompanions || m.Entry.Kind is ModelKind.Model or ModelKind.Broken)
            && words.All(w => (m.Name + " " + m.Details).Contains(w, StringComparison.CurrentCultureIgnoreCase)));
        Models.Clear();
        foreach (var model in visible)
            Models.Add(model);
        // Clearing the list cleared the selection of the list box.
        if (selected is not null && Models.Contains(selected))
            SelectedModel = selected;
    }

    partial void OnSelectedModelChanging(ModelItemViewModel? oldValue, ModelItemViewModel? newValue)
    {
        if (oldValue is not null && newValue is not null && oldValue != newValue)
            SaveProfile(oldValue.Entry);
    }

    partial void OnSelectedModelChanged(ModelItemViewModel? value)
    {
        if (value is null)
            return;
        var settings = _workspace.Settings.Current;
        var profile = settings.Profiles.GetValueOrDefault(value.Entry.Path) ?? DefaultProfile(value.Entry);
        Editor.Load(profile, value.Entry, _workspace.Models);
        if (profile.TensorSplit.Count > 0)
        {
            foreach (var (device, share) in profile.Devices.Zip(profile.TensorSplit))
            {
                if (Gpus.FirstOrDefault(g => g.Id == device) is { } gpu)
                    gpu.Share = share;
            }
        }
        _manualSplitShown = !Editor.AutomaticSplit;
        OnPropertyChanged(nameof(IsManualSplit));
        Estimate = null;
        ScheduleEstimate(TimeSpan.Zero);
    }

    private LaunchProfile DefaultProfile(ModelEntry model) => new()
    {
        ContextSize = Math.Min(32768, model.ContextLength > 0 ? model.ContextLength : 32768),
        Threads = Math.Max(1, Environment.ProcessorCount / 2),
    };

    /// <summary>Saves the settings of the selected model.</summary>
    public void Save()
    {
        if (SelectedModel is { } model)
            SaveProfile(model.Entry);
    }

    private void SaveProfile(ModelEntry model)
    {
        if (model.Kind != ModelKind.Model)
            return;
        var profile = CurrentProfile(model);
        _workspace.Settings.Update(s => s with
        {
            LastModel = model.Path,
            Profiles = new Dictionary<string, LaunchProfile>(s.Profiles) { [model.Path] = profile },
        });
    }

    private LaunchProfile CurrentProfile(ModelEntry model)
    {
        var selected = Gpus.Where(g => g.IsSelected).ToList();
        return Editor.ToProfile(model.Path, [.. selected.Select(g => g.Id)], [.. selected.Select(g => g.Share)]);
    }

    // ---- Devices ----

    private void ShowHardware()
    {
        var devices = _workspace.Hardware.Devices;
        if (!devices.Select(d => d.Id).SequenceEqual(Gpus.Select(g => g.Id)))
        {
            _selectingDevices = true;
            var saved = _workspace.Settings.Current.SelectedDevices;
            Gpus.Clear();
            foreach (var device in devices)
            {
                var item = new GpuItemViewModel(device) { IsSelected = saved?.Contains(device.Id) ?? !device.IsIntegrated };
                item.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(GpuItemViewModel.IsSelected))
                        OnDeviceSelectionChanged();
                    else if (e.PropertyName == nameof(GpuItemViewModel.Share) && IsManualSplit)
                        ScheduleEstimate();
                };
                Gpus.Add(item);
            }
            _selectingDevices = false;
            OnPropertyChanged(nameof(HasGpus));
            OnPropertyChanged(nameof(CanSplit));
            OnPropertyChanged(nameof(IsManualSplit));
        }
        else
        {
            foreach (var (gpu, device) in Gpus.Zip(devices))
                gpu.Device = device;
        }
        UpdateAvailableMemory();
        UpdateBadges();

        // The free memory changes a little all the time.
        int[] free = [.. devices.Select(d => d.FreeMiB), _workspace.Hardware.Memory.AvailableMiB / 16];
        if (free.Length != _estimatedFree.Count || free.Zip(_estimatedFree).Any(f => Math.Abs(f.First - f.Second) > SignificantMiB))
            ScheduleEstimate();
    }

    private void OnDeviceSelectionChanged()
    {
        if (_selectingDevices)
            return;
        _workspace.Settings.Update(s => s with { SelectedDevices = [.. Gpus.Where(g => g.IsSelected).Select(g => g.Id)] });
        OnPropertyChanged(nameof(CanSplit));
        OnPropertyChanged(nameof(IsManualSplit));
        UpdateAvailableMemory();
        ScheduleEstimate();
        UpdateBadges();
    }

    private void UpdateAvailableMemory()
    {
        var selected = Gpus.Where(g => g.IsSelected).Select(g => g.Device).ToList();
        var memory = _workspace.Hardware.Memory;
        if (selected.Count == 0)
        {
            AvailableMemoryText = string.Format(Strings.CpuOnly, Format.GiB(memory.AvailableMiB));
            return;
        }
        // An integrated GPU has no more than the system has.
        double free = selected.Where(d => !d.IsIntegrated).Sum(d => d.FreeMiB);
        if (selected.Any(d => d.IsIntegrated))
            free += Math.Min(memory.AvailableMiB, selected.Where(d => d.IsIntegrated).Sum(d => (double)d.FreeMiB));
        AvailableMemoryText = string.Format(Strings.AvailableOnDevices, Format.GiB(free), selected.Count,
            Format.GiB(memory.AvailableMiB));
    }

    // ---- Estimate ----

    private void OnEditorChanged()
    {
        if (SelectedModel is { } model)
            Editor.ApplyLimits(Editor.Parallel, model.Entry);
        // A manual split starts from the planned one.
        if (!Editor.AutomaticSplit && Estimate?.Estimate.Profile is { TensorSplit.Count: > 1 } planned
            && !_manualSplitShown)
        {
            foreach (var (device, share) in planned.Devices.Zip(planned.TensorSplit))
            {
                if (Gpus.FirstOrDefault(g => g.Id == device) is { } gpu)
                    gpu.Share = share;
            }
        }
        _manualSplitShown = !Editor.AutomaticSplit;
        OnPropertyChanged(nameof(IsManualSplit));
        ScheduleEstimate();
        UpdateBadges();
    }

    private EstimateRequest CreateRequest(ModelEntry model)
    {
        var profile = CurrentProfile(model);
        ModelEntry? Find(string? path) => path is null ? null : _workspace.Models.FirstOrDefault(m => m.Path == path);
        return new EstimateRequest(profile, model, profile.UsesDraftModel ? Find(profile.DraftModelPath) : null,
            Find(profile.MmprojPath), _workspace.Hardware, _workspace.Settings.Current,
            _instances.PendingMemory(_workspace.Hardware.Devices));
    }

    private void ScheduleEstimate(TimeSpan? delay = null) => _ = EstimateAsync(delay ?? EstimateDelay);

    private async Task EstimateAsync(TimeSpan delay)
    {
        _estimateCancellation?.Cancel();
        if (SelectedModel is not { } model || _workspace.Hardware.Memory.TotalMiB == 0)
            return;
        var cancellation = _estimateCancellation = new CancellationTokenSource();
        try
        {
            await Task.Delay(delay, cancellation.Token);
            if (Editor.IsRadiance)
            {
                ShowRadiance(model.Entry);
                return;
            }
            RadianceError = "";
            RadianceNote = "";
            var request = CreateRequest(model.Entry);
            IsEstimating = true;
            _estimatedFree = [.. _workspace.Hardware.Devices.Select(d => d.FreeMiB),
                _workspace.Hardware.Memory.AvailableMiB / 16];
            var result = await Task.Run(() => _estimator.EstimateAsync(request, cancellation.Token), cancellation.Token);
            if (cancellation.IsCancellationRequested)
                return;
            Estimate = new EstimateViewModel(result, request.Profile);
            CommandPreview = ServerLaunch.LlamaCpp(_workspace.Llama, result.Profile).Preview;
            if (result.Verdict is Verdict.NotRunnable)
                model.Estimate = result;
        }
        catch (OperationCanceledException)
        {
            // replaced by a newer one
        }
        finally
        {
            if (_estimateCancellation == cancellation)
                IsEstimating = false;
        }
    }

    /// <summary>radiance has no estimate; what it will run, and what is wrong.</summary>
    private void ShowRadiance(ModelEntry model)
    {
        Estimate = null;
        var profile = CurrentProfile(model);
        try
        {
            CommandPreview = _workspace.CreateLaunch(profile).Preview;
            RadianceError = "";
        }
        catch (LaunchException ex)
        {
            CommandPreview = "";
            RadianceError = ex.Message;
        }
        RadianceNote = !_workspace.NeedsConversion(model.Path) ? ""
            : _workspace.Conversion.IsCached(model.Path) ? Strings.RadianceConverted
            : string.Format(Strings.RadianceWillConvert, Format.GiB(model.SizeBytes / (1024.0 * 1024)));
    }

    // ---- Badges of the model list ----

    /// <summary>Estimates all models with the devices and the cache settings that are selected now.</summary>
    private void UpdateBadges()
    {
        if (_allModels.Count == 0 || _workspace.Hardware.Memory.TotalMiB == 0)
            return;
        var key = string.Join('|', Gpus.Where(g => g.IsSelected).Select(g => $"{g.Id}:{g.Device.FreeMiB / 512}"))
            + $"|{Editor.CacheTypeK}|{Editor.CacheTypeV}|{Editor.BatchSize}|{Editor.UBatchSize}|{Editor.FlashAttention}";
        if (key == _badgeKey)
            return;
        _badgeKey = key;
        _badgeCancellation?.Cancel();
        _badgeCancellation = new CancellationTokenSource();
        _ = UpdateBadgesAsync(_badgeCancellation.Token);
    }

    private async Task UpdateBadgesAsync(CancellationToken token)
    {
        var devices = Gpus.Where(g => g.IsSelected).Select(g => g.Id).ToList();
        var template = new LaunchProfile
        {
            Devices = devices,
            CacheTypeK = Editor.CacheTypeK,
            CacheTypeV = Editor.CacheTypeV,
            FlashAttention = Editor.FlashAttention,
            BatchSize = Editor.BatchSize,
            UBatchSize = Editor.UBatchSize,
            ContextSize = 8192,
        };
        var hardware = _workspace.Hardware;
        var settings = _workspace.Settings.Current;
        try
        {
            await Task.Delay(EstimateDelay, token);
            await Parallel.ForEachAsync(_allModels.Where(m => m.Entry.Kind == ModelKind.Model).ToList(),
                new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = token },
                async (model, ct) =>
                {
                    var request = new EstimateRequest(template with { ModelPath = model.Entry.Path }, model.Entry, null,
                        null, hardware, settings, new Dictionary<string, double>(), Quick: true);
                    var result = await _estimator.EstimateAsync(request, ct);
                    Dispatcher.UIThread.Post(() => model.Estimate = result);
                });
        }
        catch (OperationCanceledException)
        {
            // replaced by a newer one
        }
    }

    // ---- Commands ----

    [RelayCommand]
    private void ApplyMaxContext()
    {
        if (Estimate is { HasMaxContext: true } estimate)
            Editor.ContextSize = estimate.Estimate.MaxContext;
    }

    [RelayCommand]
    private void ApplySuggestion()
    {
        if (Estimate?.Estimate.Suggestion is not { } suggestion)
            return;
        Editor.ContextSize = suggestion.ContextSize;
        Editor.AutomaticSplit = true;
        Editor.CpuMoeLayers = suggestion.CpuMoeLayers;
        Editor.AllGpuLayers = suggestion.GpuLayers is null;
        if (suggestion.GpuLayers is { } layers)
            Editor.GpuLayers = layers;
    }

    [RelayCommand]
    private async Task CopyCommandAsync()
    {
        await _dialogs.CopyAsync(CommandPreview);
        RiceToast.ShowSuccess(Strings.Copied);
    }

    [RelayCommand]
    private Task ReloadModelsAsync() => _workspace.ReloadModelsAsync();

    [RelayCommand]
    private void ResetProfile()
    {
        if (SelectedModel is not { } model)
            return;
        Editor.Load(DefaultProfile(model.Entry), model.Entry, _workspace.Models);
        OnEditorChanged();
    }

    private bool CanStart() => !IsBuilding && SelectedModel?.Entry.Kind == ModelKind.Model;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        if (SelectedModel is not { } model)
            return;
        Save();
        if (Editor.IsRadiance)
        {
            await StartRadianceAsync(model);
            return;
        }

        try
        {
            // The memory may have changed since the last estimate.
            await _workspace.RefreshHardwareAsync();
            var request = CreateRequest(model.Entry);
            var estimate = await Task.Run(() => _estimator.EstimateAsync(request, CancellationToken.None));
            Estimate = new EstimateViewModel(estimate, request.Profile);
            if (!_workspace.Llama.HasServer)
            {
                RiceToast.ShowError(string.Format(Strings.ServerNotFound, _workspace.Llama.Server));
                return;
            }
            if (!estimate.CanStart
                && !await _dialogs.ConfirmAsync($"{Estimate.Title}\n{Estimate.Message}\n\n{Strings.StartAnyway}", Strings.Start))
                return;

            var port = _instances.FindFreePort(request.Profile.Port);
            if (port != request.Profile.Port)
                RiceToast.ShowInfo(string.Format(Strings.PortInUse, request.Profile.Port, port));
            var profile = estimate.Profile with { Port = port };
            await _instances.StartAsync(profile, model.Name, _workspace.CreateLaunch(profile), estimate);
            Started?.Invoke(this, EventArgs.Empty);
        }
        catch (BuildInProgressException)
        {
            RiceToast.ShowError(Strings.BuildInProgress);
        }
    }

    /// <summary>Without an estimate: radiance plans its memory itself, with the reserves as headroom.</summary>
    private async Task StartRadianceAsync(ModelItemViewModel model)
    {
        var radiance = _workspace.Radiance;
        if (!radiance.HasServer)
        {
            RiceToast.ShowError(string.Format(Strings.ServerNotFound, radiance.Server));
            return;
        }
        try
        {
            var profile = CurrentProfile(model.Entry);
            var port = _instances.FindFreePort(profile.Port);
            if (port != profile.Port)
                RiceToast.ShowInfo(string.Format(Strings.PortInUse, profile.Port, port));
            profile = profile with { Port = port };
            await _instances.StartAsync(profile, model.Name, _workspace.CreateLaunch(profile),
                new Dictionary<string, double>());
            Started?.Invoke(this, EventArgs.Empty);
        }
        catch (LaunchException ex)
        {
            RiceToast.ShowError(ex.Message);
        }
        catch (BuildInProgressException)
        {
            RiceToast.ShowError(Strings.BuildInProgress);
        }
    }

    /// <summary>Estimates everything again.</summary>
    public void Reestimate()
    {
        _badgeKey = "";
        ScheduleEstimate();
        UpdateBadges();
    }

    /// <summary>Rebuilds the texts made in code after the UI language changed.</summary>
    public void RefreshTexts()
    {
        foreach (var model in _allModels)
            model.RefreshTexts();
        foreach (var gpu in Gpus)
            gpu.RefreshTexts();
        if (Estimate is { } estimate && SelectedModel is { } model1)
            Estimate = new EstimateViewModel(estimate.Estimate, CurrentProfile(model1.Entry));
        UpdateAvailableMemory();
    }
}
