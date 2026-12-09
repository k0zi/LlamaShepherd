using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KD.Avalonia.Rice.Controls;
using KD.Avalonia.Rice.Notifications;
using LlamaShepherd.App.Resources;
using LlamaShepherd.App.Services;
using LlamaShepherd.Core.Launch;
using LlamaShepherd.Core.Runtime;
using LlamaShepherd.Core.Settings;
using LlamaShepherd.Core.Source;

namespace LlamaShepherd.App.ViewModels;

/// <summary>Where the settings of one engine are kept.</summary>
public sealed record EngineSettings(
    Func<AppSettings, string> Directory,
    Func<AppSettings, string, AppSettings> WithDirectory,
    Func<AppSettings, DateTimeOffset?> LastCheck,
    Func<AppSettings, DateTimeOffset?, AppSettings> WithLastCheck)
{
    public static EngineSettings LlamaCpp { get; } = new(
        s => s.LlamaDirectory, (s, d) => s with { LlamaDirectory = d },
        s => s.LastUpdateCheck, (s, t) => s with { LastUpdateCheck = t });

    public static EngineSettings Radiance { get; } = new(
        s => s.RadianceDirectory, (s, d) => s with { RadianceDirectory = d },
        s => s.RadianceLastUpdateCheck, (s, t) => s with { RadianceLastUpdateCheck = t });
}

/// <summary>Where an engine is; downloads, updates and builds it.</summary>
public sealed partial class EngineSourceViewModel : ObservableObject
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromDays(1);
    private static readonly TimeSpan LogInterval = TimeSpan.FromMilliseconds(300);

    /// <summary>All lines would make the text slow; copying takes the whole log.</summary>
    private const int ShownLines = 200;

    private readonly Workspace _workspace;
    private readonly IDialogService _dialogs;
    private readonly EngineSource _source;
    private readonly EngineSettings _settings;
    private readonly DispatcherTimer _logTimer;
    private LogBuffer _log = new();
    private long _shownVersion;
    private SourceState _state = new(SourceKind.Missing);
    private Exception? _error;
    private CancellationTokenSource? _cancellation;
    private Task _running = Task.CompletedTask;
    private bool _inspected;

    public EngineSourceViewModel(Workspace workspace, IDialogService dialogs, EngineSource source, EngineSettings settings)
    {
        _workspace = workspace;
        _dialogs = dialogs;
        _source = source;
        _settings = settings;
        _directory = settings.Directory(workspace.Settings.Current);
        _logTimer = new DispatcherTimer(LogInterval, DispatcherPriority.Background, (_, _) => ShowLog());
        _logTimer.Stop();
    }

    /// <summary>The binaries are others now, so the devices and estimates are too.</summary>
    public event EventHandler? InstallationChanged;

    /// <summary>One of <see cref="Core.Launch.Engine"/>.</summary>
    public string Name => _source.Engine.Name;

    [ObservableProperty] private string _directory;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDownload), nameof(CanCheck), nameof(CanUpdate), nameof(CanBuild))]
    [NotifyCanExecuteChangedFor(nameof(ChooseCommand), nameof(DownloadCommand), nameof(CheckCommand), nameof(UpdateCommand),
        nameof(BuildCommand))]
    private bool _isBusy;

    /// <summary>A download, update or build; not just the search for updates.</summary>
    [ObservableProperty] private bool _isChanging;

    [ObservableProperty] private string _stepText = "";

    [ObservableProperty] private double _fraction;

    [ObservableProperty] private bool _isIndeterminate = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLog))]
    private string _logText = "";

    [ObservableProperty] private InfoBarKind _statusKind;

    [ObservableProperty] private string _statusTitle = "";

    [ObservableProperty] private string _statusMessage = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _errorText = "";

    [ObservableProperty] private string _details = "";

    /// <summary>Shown in the menu.</summary>
    [ObservableProperty] private bool _hasUpdate;

    public bool HasError => ErrorText.Length > 0;

    public bool HasLog => LogText.Length > 0;

    public bool CanDownload => !IsBusy && _inspected && _state.Kind == SourceKind.Missing;

    public bool CanCheck => !IsBusy && _state is { Kind: SourceKind.Repository, Remote: not null };

    public bool CanUpdate => !IsBusy && _state.CanUpdate;

    public bool CanBuild => !IsBusy && _state.Kind == SourceKind.Repository;

    public bool NeedsBuild => _state is { NeedsBuild: true, CanUpdate: false };

    private bool CanChoose => !IsBusy;

    public async Task RefreshAsync()
    {
        var directory = Directory;
        SourceState state;
        try
        {
            state = await Task.Run(() => _source.InspectAsync(directory, CancellationToken.None));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            state = new SourceState(SourceKind.Other);
            _error ??= ex;
        }
        if (directory != Directory)
            return; // another one was chosen in the meantime
        _state = state;
        _inspected = true;
        RefreshTexts();
        OnPropertyChanged(nameof(CanDownload));
        OnPropertyChanged(nameof(CanCheck));
        OnPropertyChanged(nameof(CanUpdate));
        OnPropertyChanged(nameof(CanBuild));
        OnPropertyChanged(nameof(NeedsBuild));
        DownloadCommand.NotifyCanExecuteChanged();
        CheckCommand.NotifyCanExecuteChanged();
        UpdateCommand.NotifyCanExecuteChanged();
        BuildCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Looks at the directory, and once a day for an update. Without network nothing is said.</summary>
    public async Task InitializeAsync()
    {
        await RefreshAsync();
        var last = _settings.LastCheck(_workspace.Settings.Current);
        if (!CanCheck || (last is { } time && DateTimeOffset.Now - time < CheckInterval && time <= DateTimeOffset.Now))
            return;
        await StartAsync(changing: false, FetchAsync);
        if (_error is not null)
        {
            _error = null;
            RefreshTexts();
        }
        else if (_state.Behind > 0)
        {
            RiceToast.ShowInfo(string.Format(Strings.LlamaUpdateFound, Name, _state.Behind));
        }
    }

    /// <summary>Cancels what is running, and waits for its end.</summary>
    public Task CancelAsync()
    {
        _cancellation?.Cancel();
        return _running;
    }

    /// <summary>Rebuilds the texts made in code.</summary>
    public void RefreshTexts()
    {
        if (!_inspected)
            return;
        var installation = _workspace.Installation(Name);
        var server = Path.GetFileName(installation.Server);
        (StatusKind, StatusTitle) = _state switch
        {
            { Kind: SourceKind.Missing } => (InfoBarKind.Warning, string.Format(Strings.LlamaMissing, Name)),
            { Kind: SourceKind.Binaries } => (InfoBarKind.Info, Strings.LlamaBinaries),
            { Kind: SourceKind.Other } => (InfoBarKind.Error, string.Format(Strings.LlamaOther, Name)),
            { IsBuildIncomplete: true } => (InfoBarKind.Warning, Strings.LlamaBuildIncomplete),
            { HasBinaries: false } => (InfoBarKind.Warning, Strings.LlamaNotBuilt),
            { Behind: > 0 } => (InfoBarKind.Info, string.Format(Strings.LlamaUpdateFound, Name, _state.Behind)),
            { IsBuildOutdated: true } => (InfoBarKind.Info, Strings.LlamaBuildOutdated),
            { Upstream: null } => (InfoBarKind.Info, Strings.LlamaBuilt),
            _ => (InfoBarKind.Success, Strings.LlamaUpToDate),
        };
        StatusMessage = _state.Kind switch
        {
            SourceKind.Missing => string.Format(Strings.LlamaMissingHint, _source.Url),
            SourceKind.Binaries => Strings.LlamaBinariesHint,
            SourceKind.Other => string.Format(Strings.LlamaOtherHint, server),
            _ => _state.Blocker switch
            {
                UpdateBlocker.NoUpstream => string.Format(Strings.LlamaNoUpstream, _state.Branch),
                UpdateBlocker.Diverged => string.Format(Strings.LlamaDiverged, _state.Ahead, _state.Upstream),
                UpdateBlocker.Modified => string.Format(Strings.LlamaModified, _state.Modified),
                _ => "",
            },
        };
        ErrorText = _error is null ? "" : Describe(_error);
        HasUpdate = _state.CanUpdate;

        var lines = new List<string>();
        if (_state.Kind == SourceKind.Repository)
        {
            var checkedAt = _settings.LastCheck(_workspace.Settings.Current) is { } time
                ? string.Format(Strings.LlamaLastCheck, time.LocalDateTime.ToString("g", CultureInfo.CurrentUICulture))
                : Strings.LlamaNeverChecked;
            lines.Add(string.Format(Strings.LlamaSourceDetails, _state.Branch, _state.ShortHead, _state.RemoteUrl ?? "–"));
            lines.Add(checkedAt);
        }
        if (_state.Kind != SourceKind.Missing)
        {
            var version = _state.Version?.Text ?? (installation.HasServer ? "?" : string.Format(Strings.LlamaNoServer, server));
            lines.Add(string.Format(Strings.LlamaBuildDetails, installation.BinDirectory, version));
            if (installation is LlamaInstallation { HasServer: true, HasFitParams: false })
                lines.Add(Strings.FitParamsMissing);
            if (installation is RadianceInstallation { HasServer: true, HasConverter: false })
                lines.Add(Strings.ConverterMissing);
        }
        Details = string.Join('\n', lines);
    }

    [RelayCommand(CanExecute = nameof(CanChoose))]
    private async Task ChooseAsync()
    {
        var path = await _dialogs.PickFolderAsync(Name, Directory);
        if (path is null)
            return;
        path = _source.Engine.Normalize(path);
        // A directory with other things in it is taken as the place for the new one.
        var below = Path.Combine(path, _source.Engine.FolderName);
        if (await KindAsync(path) == SourceKind.Other && await KindAsync(below) != SourceKind.Other)
            path = below;

        Directory = path;
        _error = null;
        _workspace.Settings.Update(s => _settings.WithLastCheck(_settings.WithDirectory(s, path), null));
        ResetDevices();
        await RefreshAsync();
        InstallationChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task<SourceKind> KindAsync(string path)
    {
        try
        {
            return (await Task.Run(() => _source.InspectAsync(path, CancellationToken.None))).Kind;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return SourceKind.Other;
        }
    }

    [RelayCommand(CanExecute = nameof(CanDownload))]
    private async Task DownloadAsync()
    {
        if (!await _dialogs.ConfirmAsync(string.Format(Strings.ConfirmDownload, _source.Url, Directory, Name), Strings.DownloadAndBuild))
            return;
        await StartAsync(changing: true, async token =>
        {
            _source.CheckPrerequisites(Directory);
            SetStep(Strings.StepDownload);
            await _source.CloneAsync(Directory, Add, token);
            SaveCheckTime();
            await BuildStepAsync(token);
        });
    }

    [RelayCommand(CanExecute = nameof(CanCheck))]
    private Task CheckAsync() => StartAsync(changing: false, FetchAsync);

    [RelayCommand(CanExecute = nameof(CanUpdate))]
    private async Task UpdateAsync()
    {
        if (!await _dialogs.ConfirmAsync(
                string.Format(Strings.ConfirmUpdate, _state.Behind, _state.RemoteUrl ?? _state.Remote), Strings.UpdateAndBuild))
            return;
        await StartAsync(changing: true, async token =>
        {
            _source.CheckPrerequisites(Directory); // before the source is ahead of the binaries
            SetStep(Strings.StepUpdate);
            await _source.UpdateAsync(Directory, Add, token);
            await BuildStepAsync(token);
        });
    }

    [RelayCommand(CanExecute = nameof(CanBuild))]
    private Task BuildAsync() => StartAsync(changing: true, BuildStepAsync);

    [RelayCommand]
    private Task StopAsync() => CancelAsync();

    [RelayCommand]
    private async Task CopyLogAsync()
    {
        await _dialogs.CopyAsync(string.Join('\n', _log.Snapshot()));
        RiceToast.ShowSuccess(Strings.Copied);
    }

    private async Task FetchAsync(CancellationToken token)
    {
        SetStep(Strings.StepCheck);
        await _source.FetchAsync(Directory, Add, token);
        SaveCheckTime();
    }

    private Task BuildStepAsync(CancellationToken token)
    {
        SetStep(Strings.StepBuild);
        return _source.BuildAsync(Directory, Add, token);
    }

    private void SaveCheckTime() => _workspace.Settings.Update(s => _settings.WithLastCheck(s, DateTimeOffset.Now));

    /// <summary>The devices are those llama.cpp reports.</summary>
    private void ResetDevices()
    {
        if (Name == Core.Launch.Engine.LlamaCpp)
            _workspace.ResetDevices();
    }

    private Task StartAsync(bool changing, Func<CancellationToken, Task> work)
    {
        if (IsBusy)
            return _running;
        return _running = RunAsync(changing, work);
    }

    private async Task RunAsync(bool changing, Func<CancellationToken, Task> work)
    {
        using var cancellation = _cancellation = new CancellationTokenSource();
        var cancelled = false;
        _log = new LogBuffer();
        _shownVersion = 0;
        LogText = "";
        _error = null;
        ErrorText = "";
        IsBusy = true;
        IsChanging = changing;
        _logTimer.Start();
        try
        {
            await work(cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (Exception ex) when (ex is SourceException or IOException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception)
        {
            _error = ex;
        }
        finally
        {
            _cancellation = null;
            _logTimer.Stop();
            ShowLog();
            await RefreshAsync();
            IsBusy = false;
            IsChanging = false;
        }
        if (!changing)
            return;
        ResetDevices();
        InstallationChanged?.Invoke(this, EventArgs.Empty);
        if (cancelled)
            RiceToast.ShowInfo(Strings.LlamaCancelled);
        else if (_error is not null)
            RiceToast.ShowError(ErrorText);
        else
            RiceToast.ShowSuccess(string.Format(Strings.LlamaBuildDone, Name));
    }

    private void SetStep(string text)
    {
        StepText = text;
        IsIndeterminate = true;
        Fraction = 0;
    }

    // Comes from any thread.
    private void Add(string line) => _log.Add(line);

    private void ShowLog()
    {
        if (_log.Version == _shownVersion)
            return;
        _shownVersion = _log.Version;
        var lines = _log.Snapshot();
        LogText = string.Join('\n', lines.Skip(Math.Max(0, lines.Count - ShownLines)));
        // git and make both print "NN%"; a line that starts a command begins anew.
        for (var i = lines.Count - 1; i >= 0 && !lines[i].StartsWith("$ ", StringComparison.Ordinal); i--)
        {
            if (Percent().Match(lines[i]) is not { Success: true } match)
                continue;
            Fraction = Math.Min(1, int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) / 100.0);
            IsIndeterminate = false;
            return;
        }
        IsIndeterminate = true;
    }

    private string Describe(Exception error)
    {
        var radiance = Name == Core.Launch.Engine.Radiance;
        return error is SourceException source
            ? string.Format(source.Error switch
            {
                SourceError.NotEmpty => Strings.ErrorNotEmpty,
                SourceError.DiskSpace => Strings.ErrorDiskSpace,
                SourceError.MissingTools => Strings.ErrorMissingTools,
                SourceError.InUse => Strings.ErrorInUse,
                SourceError.Blocked => Strings.ErrorBlocked,
                SourceError.CommandFailed => Strings.ErrorCommandFailed,
                _ => Strings.ErrorNoBinaries,
            }, source.Detail, radiance ? Strings.RadianceToolsHint : Strings.LlamaToolsHint,
                radiance ? "radiance, rad-convert" : "llama-server, llama-fit-params")
            : error is BuildInProgressException ? Strings.BuildInProgress : error.Message;
    }

    [GeneratedRegex(@"(?:^\[ *|: +)(\d{1,3})%")]
    private static partial Regex Percent();
}
