using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using LlamaShepherd.Core.Launch;

namespace LlamaShepherd.Core.Runtime;

public enum InstanceState
{
    /// <summary>Work before the start, e.g. the conversion of the model.</summary>
    Preparing,
    Starting,
    Loading,
    Ready,
    Stopping,
    Stopped,
    Failed,
}

/// <summary>One server process.</summary>
public sealed partial class ServerInstance
{
    private const int SigTerm = 15;

    private static readonly TimeSpan HealthInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(10);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };

    private readonly ServerLaunch _launch;
    private readonly TaskCompletionSource _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _preparation = new();
    private Process? _process;
    private int _stopRequested;

    internal ServerInstance(LaunchProfile profile, string modelName, ServerLaunch launch,
        IReadOnlyDictionary<string, double> predicted)
    {
        Profile = profile;
        ModelName = modelName;
        Predicted = predicted;
        _launch = launch;
        CommandText = launch.Preview;
        if (launch.Prepares)
            State = InstanceState.Preparing;
    }

    public LaunchProfile Profile { get; }

    public string ModelName { get; }

    /// <summary>What is run; before the preparation what will be run.</summary>
    public string CommandText { get; private set; }

    /// <summary>Estimated MiB per device.</summary>
    public IReadOnlyDictionary<string, double> Predicted { get; }

    public LogBuffer Log { get; } = new();

    public InstanceState State { get; private set; } = InstanceState.Starting;

    public int? ProcessId { get; private set; }

    public int? ExitCode { get; private set; }

    public DateTimeOffset StartedAt { get; } = DateTimeOffset.Now;

    public bool IsRunning => State is InstanceState.Preparing or InstanceState.Starting or InstanceState.Loading
        or InstanceState.Ready or InstanceState.Stopping;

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
        ServerCommand command;
        try
        {
            command = await _launch.PrepareAsync(Log.Add, _preparation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Log.Add("Cancelled.");
            End(InstanceState.Stopped);
            return;
        }
        catch (Exception ex) when (ex is ConversionException or IOException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception)
        {
            Log.Add(ex.Message);
            End(InstanceState.Failed);
            return;
        }
        if (_stopRequested != 0)
        {
            End(InstanceState.Stopped);
            return;
        }
        SetState(InstanceState.Starting, InstanceState.Preparing);

        CommandText = command.Text;
        Log.Add("$ " + CommandText);
        var process = new Process { StartInfo = command.ToStartInfo(), EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => AddLog(e.Data);
        process.ErrorDataReceived += (_, e) => AddLog(e.Data);
        process.Exited += (_, _) => _ = OnExitedAsync(process);
        try
        {
            await spawner.StartAsync(process).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Add(ex.Message);
            End(InstanceState.Failed);
            return;
        }
        _process = process;
        ProcessId = process.Id;
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        SetState(InstanceState.Loading, InstanceState.Starting);
        _ = WatchHealthAsync();
        if (_stopRequested != 0)
            Kill(process.Id, SigTerm); // asked while it was started
    }

    private void End(InstanceState state)
    {
        _exited.TrySetResult();
        SetState(state);
    }

    /// <summary>
    /// Asks the server to stop. Only one SIGTERM is sent: llama-server takes a second one as the order to exit at
    /// once. It is killed when it does not react.
    /// </summary>
    public async Task StopAsync()
    {
        if (Interlocked.Exchange(ref _stopRequested, 1) == 0 && !_exited.Task.IsCompleted)
        {
            SetState(InstanceState.Stopping);
            if (ProcessId is { } pid)
                Kill(pid, SigTerm);
            else
                await _preparation.CancelAsync().ConfigureAwait(false);
        }
        try
        {
            await _exited.Task.WaitAsync(StopTimeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            try
            {
                _process?.Kill(entireProcessTree: true);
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

    private async Task OnExitedAsync(Process process)
    {
        try
        {
            await process.WaitForExitAsync().ConfigureAwait(false); // also drains the output
            ExitCode = process.ExitCode;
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
