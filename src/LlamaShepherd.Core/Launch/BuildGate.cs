namespace LlamaShepherd.Core.Launch;

/// <summary>The binary is being built right now.</summary>
public sealed class BuildInProgressException() : IOException("llama.cpp is being built");

/// <summary>
/// Keeps binaries from being started while they are built: a half finished set of libraries crashes or gives wrong
/// results.
/// </summary>
public sealed class BuildGate
{
    private readonly Lock _lock = new();
    private readonly List<string> _used = [];
    private string? _directory;
    private TaskCompletionSource? _unused;

    /// <summary>The directory that is being built; <c>null</c> when none is.</summary>
    public string? Directory
    {
        get
        {
            lock (_lock)
                return _directory;
        }
    }

    /// <summary>Raised on any thread, when a build begins or ends.</summary>
    public event EventHandler? Changed;

    /// <summary>The file is used until the result is disposed.</summary>
    /// <exception cref="BuildInProgressException" />
    public IDisposable Use(string fileName)
    {
        lock (_lock)
        {
            if (_directory is { } directory && IsInside(fileName, directory))
                throw new BuildInProgressException();
            _used.Add(fileName);
        }
        return new Release(() => EndUse(fileName));
    }

    /// <summary>Closes the directory, and waits until the files in it are no longer used.</summary>
    /// <exception cref="BuildInProgressException" />
    public async Task<IDisposable> BeginBuildAsync(string directory, CancellationToken cancellationToken)
    {
        Task unused;
        lock (_lock)
        {
            if (_directory is not null)
                throw new BuildInProgressException();
            _directory = directory;
            _unused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            unused = _unused.Task;
            CompleteWhenUnused();
        }
        Changed?.Invoke(this, EventArgs.Empty);
        var release = new Release(EndBuild);
        try
        {
            await unused.WaitAsync(cancellationToken).ConfigureAwait(false);
            return release;
        }
        catch
        {
            release.Dispose();
            throw;
        }
    }

    private void EndUse(string fileName)
    {
        lock (_lock)
        {
            _used.Remove(fileName);
            CompleteWhenUnused();
        }
    }

    private void EndBuild()
    {
        lock (_lock)
        {
            _directory = null;
            _unused = null;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void CompleteWhenUnused()
    {
        if (_directory is { } directory && !_used.Exists(f => IsInside(f, directory)))
            _unused?.TrySetResult();
    }

    private static bool IsInside(string fileName, string directory) =>
        fileName.StartsWith(Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    private sealed class Release(Action action) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0)
                action();
        }
    }
}
