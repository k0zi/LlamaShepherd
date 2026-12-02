using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using LlamaShepherd.Core.Launch;

namespace LlamaShepherd.Core.Runtime;

public enum InstanceState
{
    Starting,
    Loading,
    Ready,
    Stopping,
    Stopped,
    Failed,
}

/// <summary>One llama-server process.</summary>
public sealed partial class ServerInstance
{
    private const int SigTerm = 15;

    private static readonly TimeSpan HealthInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(10);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };

    private readonly Process _process;
    private readonly TaskCompletionSource _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _stopRequested;

    internal ServerInstance(LaunchProfile profile, string modelName, LlamaInstallation llama,
        IReadOnlyDictionary<string, double> predicted)
    {
        Profile = profile;
        ModelName = modelName;
        Predicted = predicted;
        Arguments = ArgumentBuilder.Server(profile);
        CommandText = CommandLine.Join([llama.Server, .. Arguments]);

        var info = new ProcessStartInfo(llama.Server, Arguments)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(profile.ModelPath) ?? "",
        };
        LlamaInstallation.CleanEnvironment(info);
        if (!string.IsNullOrEmpty(profile.ApiKey))
            info.Environment["LLAMA_API_KEY"] = profile.ApiKey; // the command line is visible to every user

        _process = new Process { StartInfo = info, EnableRaisingEvents = true };
        _process.OutputDataReceived += (_, e) => AddLog(e.Data);
        _process.ErrorDataReceived += (_, e) => AddLog(e.Data);
        _process.Exited += (_, _) => _ = OnExitedAsync();
    }

    public LaunchProfile Profile { get; }

    public string ModelName { get; }

    public IReadOnlyList<string> Arguments { get; }

    public string CommandText { get; }

    /// <summary>Estimated MiB per device.</summary>
    public IReadOnlyDictionary<string, double> Predicted { get; }

    public LogBuffer Log { get; } = new();

    public InstanceState State { get; private set; } = InstanceState.Starting;

    public int? ProcessId { get; private set; }

    public int? ExitCode { get; private set; }

    public DateTimeOffset StartedAt { get; } = DateTimeOffset.Now;

    public bool IsRunning => State is InstanceState.Starting or InstanceState.Loading or InstanceState.Ready
        or InstanceState.Stopping;

    /// <summary>Address for a browser or client on this computer.</summary>
    public string Url
    {
        get
        {
            var host = Profile.Host is "0.0.0.0" or "::" or "" ? "127.0.0.1" : Profile.Host;
            return $"http://{(host.Contains(':') ? $"[{host}]" : host)}:{Profile.Port}";
        }
    }

    /// <summary>Raised on any thread.</summary>
    public event EventHandler? StateChanged;

    internal async Task StartAsync(ProcessSpawner spawner)
    {
        Log.Add("$ " + CommandText);
        try
        {
            await spawner.StartAsync(_process).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Add(ex.Message);
            _exited.TrySetResult();
            SetState(InstanceState.Failed);
            return;
        }
        ProcessId = _process.Id;
        _process.StandardInput.Close();
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
        SetState(InstanceState.Loading, InstanceState.Starting);
        _ = WatchHealthAsync();
    }

    /// <summary>
    /// Asks the server to stop. Only one SIGTERM is sent: llama-server takes a second one as the order to exit at
    /// once. It is killed when it does not react.
    /// </summary>
    public async Task StopAsync()
    {
        if (Interlocked.Exchange(ref _stopRequested, 1) == 0 && ProcessId is { } pid && !_exited.Task.IsCompleted)
        {
            SetState(InstanceState.Stopping);
            Kill(pid, SigTerm);
        }
        try
        {
            await _exited.Task.WaitAsync(StopTimeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            try
            {
                _process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // gone in the meantime
            }
            await _exited.Task.WaitAsync(StopTimeout).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private async Task WatchHealthAsync()
    {
        while (!_exited.Task.IsCompleted && State == InstanceState.Loading)
        {
            try
            {
                using var response = await Http.GetAsync(Url + "/health").ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.OK)
                {
                    SetState(InstanceState.Ready, InstanceState.Loading);
                    return;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or UriFormatException)
            {
                // not listening yet
            }
            await Task.WhenAny(_exited.Task, Task.Delay(HealthInterval)).ConfigureAwait(false);
        }
    }

    private async Task OnExitedAsync()
    {
        try
        {
            await _process.WaitForExitAsync().ConfigureAwait(false); // also drains the output
            ExitCode = _process.ExitCode;
        }
        catch (InvalidOperationException)
        {
            // no exit code
        }
        _exited.TrySetResult();
        SetState(_stopRequested != 0 || ExitCode == 0 ? InstanceState.Stopped : InstanceState.Failed);
    }

    private void SetState(InstanceState state, InstanceState? onlyFrom = null)
    {
        lock (_exited)
        {
            if (onlyFrom is not null && State != onlyFrom)
                return;
            if (State is InstanceState.Stopped or InstanceState.Failed)
                return;
            State = state;
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void AddLog(string? line)
    {
        if (line is not null)
            Log.Add(line);
    }

    [LibraryImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static partial int Kill(int pid, int signal);
}
