namespace LlamaShepherd.Core.Launch;

/// <summary>The binary is being built right now.</summary>
public sealed class BuildInProgressException() : IOException("the engine is being built");

/// <summary>
/// Keeps binaries from being started while they are built: a half finished set of libraries crashes or gives wrong
/// results.
/// </summary>
public sealed class BuildGate
{
    private readonly Lock _lock = new();
    private readonly List<string> _used = [];
    private readonly Dictionary<string, TaskCompletionSource> _building = new(StringComparer.Ordinal);

    /// <summary>The directories that are being built.</summary>
    public IReadOnlyList<string> Directories
    {
        get
        {
            lock (_lock)
                return [.. _building.Keys];
        }
    }

    /// <summary>Raised on any thread, when a build begins or ends.</summary>
    public event EventHandler? Changed;

    public bool IsBuilding(string directory)
    {
        lock (_lock)
            return _building.ContainsKey(Path.TrimEndingDirectorySeparator(directory));
    }

    /// <summary>The file is used until the result is disposed.</summary>
    /// <exception cref="BuildInProgressException" />
    public IDisposable Use(string fileName)
    {
        lock (_lock)
        {
            if (_building.Keys.Any(d => IsInside(fileName, d)))
                throw new BuildInProgressException();
            _used.Add(fileName);
        }
        return new Release(() => EndUse(fileName));
    }

    /// <summary>Closes the directory, and waits until the files in it are no longer used.</summary>
    /// <exception cref="BuildInProgressException">The directory is being built already.</exception>
    public async Task<IDisposable> BeginBuildAsync(string directory, CancellationToken cancellationToken)
    {
        directory = Path.TrimEndingDirectorySeparator(directory);
        Task unused;
        lock (_lock)
        {
            if (_building.ContainsKey(directory))
                throw new BuildInProgressException();
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _building.Add(directory, completion);
            unused = completion.Task;
            CompleteWhenUnused();
        }
        Changed?.Invoke(this, EventArgs.Empty);
        var release = new Release(() => EndBuild(directory));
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

    private void EndBuild(string directory)
    {
        lock (_lock)
            _building.Remove(directory);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void CompleteWhenUnused()
    {
        foreach (var (directory, completion) in _building)
        {
            if (!_used.Exists(f => IsInside(f, directory)))
                completion.TrySetResult();
        }
    }

    private static bool IsInside(string fileName, string directory) =>
        fileName.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.Ordinal);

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
