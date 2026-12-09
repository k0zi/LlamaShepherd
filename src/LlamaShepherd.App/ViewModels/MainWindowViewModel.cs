using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using LlamaShepherd.App.Localization;
using LlamaShepherd.App.Resources;
using LlamaShepherd.App.Services;
using LlamaShepherd.Core.Runtime;

namespace LlamaShepherd.App.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject
{
    private static readonly TimeSpan HardwareInterval = TimeSpan.FromSeconds(5);

    private readonly Workspace _workspace;
    private readonly InstanceManager _manager;
    private readonly IDialogService _dialogs;
    private bool _refreshing;

    public MainWindowViewModel(LaunchViewModel launch, InstancesViewModel instances, SettingsViewModel settings,
        Workspace workspace, InstanceManager manager, IDialogService dialogs)
    {
        Launch = launch;
        Instances = instances;
        Settings = settings;
        _workspace = workspace;
        _manager = manager;
        _dialogs = dialogs;
        _currentPage = launch;
        settings.ReservesChanged += (_, _) => launch.Reestimate();
        settings.Llama.InstallationChanged += async (_, _) =>
        {
            await RefreshHardwareAsync();
            launch.Reestimate();
        };
        settings.Radiance.InstallationChanged += (_, _) => launch.Reestimate();
        // A conversion fills the cache.
        manager.Changed += (_, _) => Dispatcher.UIThread.Post(settings.RefreshConversionCache);
        Localizer.Instance.LanguageChanged += (_, _) =>
        {
            launch.RefreshTexts();
            instances.RefreshTexts();
            settings.RefreshTexts();
        };
    }

    public LaunchViewModel Launch { get; }

    public InstancesViewModel Instances { get; }

    public SettingsViewModel Settings { get; }

    [ObservableProperty]
    private ObservableObject? _currentPage;

    public async Task InitializeAsync()
    {
        await RefreshHardwareAsync();
        await _workspace.ReloadModelsAsync();
        await RefreshHardwareAsync(); // the device addresses need a model
        var timer = new DispatcherTimer(HardwareInterval, DispatcherPriority.Background,
            async (_, _) => await RefreshHardwareAsync());
        timer.Start();
        foreach (var engine in Settings.Engines)
            _ = engine.InitializeAsync();
    }

    private async Task RefreshHardwareAsync()
    {
        if (_refreshing)
            return;
        _refreshing = true;
        try
        {
            await _workspace.RefreshHardwareAsync();
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            // try again with the next tick
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>Asks what to do with running servers; <c>false</c> keeps the window open.</summary>
    public async Task<bool> CloseAsync()
    {
        var running = _manager.Running.Count;
        if (running > 0 && !await _dialogs.ConfirmAsync(string.Format(Strings.CloseWithRunning, running), Strings.StopAndClose))
            return false;
        if (Settings.Engines.Any(e => e.IsChanging)
            && !await _dialogs.ConfirmAsync(Strings.CloseWhileBuilding, Strings.CancelAndClose))
            return false;
        await Task.WhenAll(Settings.Engines.Select(e => e.CancelAsync()));
        Launch.Save();
        await _manager.StopAllAsync();
        return true;
    }
}
