using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LlamaShepherd.App.Localization;
using LlamaShepherd.App.Resources;
using LlamaShepherd.App.Services;
using LlamaShepherd.Core.Runtime;
using LlamaShepherd.Core.Settings;
using LlamaShepherd.Core.Launch;
using Material.Icons;
using Microsoft.Extensions.DependencyInjection;

namespace LlamaShepherd.App.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly Workspace _workspace;
    private readonly IDialogService _dialogs;
    private readonly InstanceManager _instances;

    public SettingsViewModel(Workspace workspace, IDialogService dialogs, InstanceManager instances,
        [FromKeyedServices(Engine.LlamaCpp)] EngineSourceViewModel llama,
        [FromKeyedServices(Engine.Radiance)] EngineSourceViewModel radiance)
    {
        _workspace = workspace;
        _dialogs = dialogs;
        _instances = instances;
        Llama = llama;
        Radiance = radiance;
        foreach (var engine in (EngineSourceViewModel[])[llama, radiance])
        {
            engine.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(EngineSourceViewModel.HasUpdate))
                    OnPropertyChanged(nameof(SettingsIcon));
            };
        }
        ModelDirectories = new ObservableCollection<string>(Current.ModelDirectories);
        RefreshConversionCache();
    }

    private AppSettings Current => _workspace.Settings.Current;

    public ObservableCollection<string> ModelDirectories { get; }

    public EngineSourceViewModel Llama { get; }

    public EngineSourceViewModel Radiance { get; }

    public IReadOnlyList<EngineSourceViewModel> Engines => [Llama, Radiance];

    /// <summary>In the menu; tells that there is an update of an engine.</summary>
    public MaterialIconKind SettingsIcon =>
        Llama.HasUpdate || Radiance.HasUpdate ? MaterialIconKind.CogRefresh : MaterialIconKind.CogOutline;

    /// <summary>Where the models converted for radiance are, and their size.</summary>
    [ObservableProperty] private string _conversionCacheText = "";

    [RelayCommand]
    private void ClearConversionCache()
    {
        // The containers of servers that run (or convert) now stay.
        var inUse = _instances.Instances.Where(i => i.IsRunning && i.Profile.IsRadiance)
            .Select(i => _workspace.Conversion.CachePath(i.Profile.ModelPath))
            .ToList();
        _workspace.Conversion.Clear(inUse);
        RefreshConversionCache();
    }

    public void RefreshConversionCache() =>
        ConversionCacheText = string.Format(Strings.ConversionCacheDetails, _workspace.Conversion.Directory,
            Format.GiB(_workspace.Conversion.Size() / (1024.0 * 1024)));

    public bool IncludeSubdirectories
    {
        get => Current.IncludeSubdirectories;
        set
        {
            _workspace.Settings.Update(s => s with { IncludeSubdirectories = value });
            OnPropertyChanged();
            _ = _workspace.ReloadModelsAsync();
        }
    }

    public int GpuReserveMiB
    {
        get => Current.GpuReserveMiB;
        set => UpdateReserve(s => s with { GpuReserveMiB = value });
    }

    public int DisplayGpuReserveMiB
    {
        get => Current.DisplayGpuReserveMiB;
        set => UpdateReserve(s => s with { DisplayGpuReserveMiB = value });
    }

    public int HostReserveMiB
    {
        get => Current.HostReserveMiB;
        set => UpdateReserve(s => s with { HostReserveMiB = value });
    }

    /// <summary>A reserve was changed, so the estimates are different.</summary>
    public event EventHandler? ReservesChanged;

    public IReadOnlyList<Language> Languages => Localizer.Languages;

    public Language SelectedLanguage
    {
        get => Localizer.Instance.Language;
        set
        {
            if (value is not null)
                Localizer.Instance.SetLanguage(value);
        }
    }

    [RelayCommand]
    private async Task AddDirectoryAsync()
    {
        var path = await _dialogs.PickFolderAsync(Strings.ModelDirectories, ModelDirectories.LastOrDefault());
        if (path is null || ModelDirectories.Contains(path))
            return;
        ModelDirectories.Add(path);
        await SaveDirectoriesAsync();
    }

    [RelayCommand]
    private Task RemoveDirectoryAsync(string path)
    {
        ModelDirectories.Remove(path);
        return SaveDirectoriesAsync();
    }

    private Task SaveDirectoriesAsync()
    {
        _workspace.Settings.Update(s => s with { ModelDirectories = [.. ModelDirectories] });
        return _workspace.ReloadModelsAsync();
    }

    private void UpdateReserve(Func<AppSettings, AppSettings> change)
    {
        _workspace.Settings.Update(change);
        ReservesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Rebuilds the texts made in code after the UI language changed.</summary>
    public void RefreshTexts()
    {
        Llama.RefreshTexts();
        Radiance.RefreshTexts();
        RefreshConversionCache();
    }
}
