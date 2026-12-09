using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KD.Avalonia.Rice.Notifications;
using LlamaShepherd.App.Resources;
using LlamaShepherd.App.Services;
using LlamaShepherd.Core.Devices;
using LlamaShepherd.Core.Launch;
using LlamaShepherd.Core.Runtime;

namespace LlamaShepherd.App.ViewModels;

public sealed partial class InstanceItemViewModel(ServerInstance instance) : ObservableObject
{
    public ServerInstance Instance => instance;

    public string Name => instance.ModelName;

    public string Details => string.Join(" · ", instance.Profile.Engine,
        instance.Profile.Devices.Count == 0 ? "CPU" : string.Join(", ", instance.Profile.Devices),
        string.Format(Strings.ContextTokens, Format.Tokens(instance.Profile.ContextSize)),
        $"{instance.Profile.Host}:{instance.Profile.Port}");

    public string StateText => instance.State switch
    {
        InstanceState.Preparing => Strings.StatePreparing,
        InstanceState.Starting => Strings.StateStarting,
        InstanceState.Loading => Strings.StateLoading,
        InstanceState.Ready => Strings.StateReady,
        InstanceState.Stopping => Strings.StateStopping,
        InstanceState.Stopped => Strings.StateStopped,
        _ => instance.ExitCode is { } code ? string.Format(Strings.StateFailedCode, code) : Strings.StateFailed,
    };

    public bool IsBusy => instance.State is InstanceState.Preparing or InstanceState.Starting or InstanceState.Loading
        or InstanceState.Stopping;

    public bool IsReady => instance.State == InstanceState.Ready;

    public bool IsFailed => instance.State == InstanceState.Failed;

    public bool IsRunning => instance.IsRunning;

    public bool IsEnded => !instance.IsRunning;

    [ObservableProperty] private string _memoryText = "";

    public void Refresh()
    {
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(Details));
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(IsReady));
        OnPropertyChanged(nameof(IsFailed));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(IsEnded));
        if (IsEnded)
            MemoryText = "";
    }

    /// <summary>Real use of the devices, next to the estimate.</summary>
    public void UpdateMemory(IReadOnlyList<GpuDevice> devices)
    {
        if (!instance.IsRunning || instance.ProcessId is not { } pid)
            return;
        var usage = GpuUsageReader.Read(pid);
        MemoryText = string.Join("   ", instance.Profile.Devices
            .Select(id => devices.FirstOrDefault(d => d.Id == id))
            .Where(d => d?.PciAddress is not null)
            .Select(d => instance.Predicted.Count == 0
                ? $"{d!.Id}: {Format.GiB(usage.GetValueOrDefault(d.PciAddress!).On(d))}" // radiance: nothing was estimated
                : string.Format(Strings.RealAndEstimated, d!.Id, Format.GiB(usage.GetValueOrDefault(d.PciAddress!).On(d)),
                    Format.GiB(instance.Predicted.GetValueOrDefault(d.Id)))));
    }
}

/// <summary>The servers that were started.</summary>
public sealed partial class InstancesViewModel : ObservableObject
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(1);

    private readonly InstanceManager _manager;
    private readonly Workspace _workspace;
    private readonly IDialogService _dialogs;
    private long _shownVersion = -1;

    public InstancesViewModel(InstanceManager manager, Workspace workspace, IDialogService dialogs)
    {
        _manager = manager;
        _workspace = workspace;
        _dialogs = dialogs;
        manager.Changed += (_, _) => Dispatcher.UIThread.Post(Sync);
        var timer = new DispatcherTimer(RefreshInterval, DispatcherPriority.Background, (_, _) => Tick());
        timer.Start();
    }

    public ObservableCollection<InstanceItemViewModel> Items { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private InstanceItemViewModel? _selected;

    [ObservableProperty] private string _logText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRunning))]
    private int _runningCount;

    public bool HasRunning => RunningCount > 0;

    public bool HasSelection => Selected is not null;

    public bool IsEmpty => Items.Count == 0;

    /// <summary>Selects the instance that was started last.</summary>
    public void SelectNewest()
    {
        Sync();
        Selected = Items.LastOrDefault();
    }

    partial void OnSelectedChanged(InstanceItemViewModel? value)
    {
        _shownVersion = -1;
        LogText = "";
        Tick();
    }

    private void Sync()
    {
        var instances = _manager.Instances;
        foreach (var gone in Items.Where(i => !instances.Contains(i.Instance)).ToList())
            Items.Remove(gone);
        foreach (var added in instances.Where(i => Items.All(x => x.Instance != i)))
            Items.Add(new InstanceItemViewModel(added));
        foreach (var item in Items)
            item.Refresh();
        Selected ??= Items.LastOrDefault();
        RunningCount = Items.Count(i => i.IsRunning);
        OnPropertyChanged(nameof(IsEmpty));
    }

    private void Tick()
    {
        foreach (var item in Items)
            item.UpdateMemory(_workspace.Hardware.Devices);
        if (Selected is not { } selected || selected.Instance.Log.Version == _shownVersion)
            return;
        _shownVersion = selected.Instance.Log.Version;
        LogText = string.Join('\n', selected.Instance.Log.Snapshot());
    }

    [RelayCommand]
    private static Task StopAsync(InstanceItemViewModel item) => item.Instance.StopAsync();

    [RelayCommand]
    private async Task RestartAsync(InstanceItemViewModel item)
    {
        var old = item.Instance;
        if (_workspace.IsBuildingEngine(old.Profile.Engine))
        {
            RiceToast.ShowError(Strings.BuildInProgress);
            return;
        }
        await old.StopAsync();
        _manager.Remove(old);
        try
        {
            var profile = old.Profile with { Port = _manager.FindFreePort(old.Profile.Port) };
            await _manager.StartAsync(profile, old.ModelName, _workspace.CreateLaunch(profile), old.Predicted);
        }
        catch (LaunchException ex)
        {
            RiceToast.ShowError(ex.Message);
        }
        catch (BuildInProgressException)
        {
            RiceToast.ShowError(Strings.BuildInProgress);
        }
        SelectNewest();
    }

    [RelayCommand]
    private void Remove(InstanceItemViewModel item) => _manager.Remove(item.Instance);

    [RelayCommand]
    private Task OpenAsync(InstanceItemViewModel item) => _dialogs.OpenUrlAsync(item.Instance.Url);

    [RelayCommand]
    private Task CopyLogAsync() => _dialogs.CopyAsync(LogText);

    /// <summary>Rebuilds the texts made in code after the UI language changed.</summary>
    public void RefreshTexts()
    {
        foreach (var item in Items)
            item.Refresh();
    }
}
