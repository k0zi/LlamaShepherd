using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LlamaShepherd.App.Localization;
using LlamaShepherd.App.Resources;
using LlamaShepherd.App.Services;
using LlamaShepherd.Core.Settings;
using Material.Icons;

namespace LlamaShepherd.App.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly Workspace _workspace;
    private readonly IDialogService _dialogs;

    public SettingsViewModel(Workspace workspace, IDialogService dialogs, LlamaSourceViewModel llama)
    {
        _workspace = workspace;
        _dialogs = dialogs;
        Llama = llama;
        llama.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LlamaSourceViewModel.HasUpdate))
                OnPropertyChanged(nameof(SettingsIcon));
        };
        ModelDirectories = new ObservableCollection<string>(Current.ModelDirectories);
    }

    private AppSettings Current => _workspace.Settings.Current;

    public ObservableCollection<string> ModelDirectories { get; }

    public LlamaSourceViewModel Llama { get; }

    /// <summary>In the menu; tells that there is an update of llama.cpp.</summary>
    public MaterialIconKind SettingsIcon => Llama.HasUpdate ? MaterialIconKind.CogRefresh : MaterialIconKind.CogOutline;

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
    public void RefreshTexts() => Llama.RefreshTexts();
}
