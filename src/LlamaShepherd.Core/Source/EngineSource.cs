using LlamaShepherd.Core.Launch;

namespace LlamaShepherd.Core.Source;

/// <summary>
/// Downloads, updates and builds the source of an engine. An update only moves the checked out branch forward to its
/// remote branch; nothing of the user is ever stashed, reset or overwritten.
/// </summary>
/// <param name="url">Repository to download from; by default that of the engine.</param>
public sealed class EngineSource(EngineDefinition engine, IToolRunner tools, ICommandRunner commands, BuildGate gate,
    string? url = null)
{
    private const string MarkerName = ".llamashepherd-building";

    /// <summary>The commit of the last successful build, for engines that do not tell it themselves.</summary>
    private const string CommitName = ".llamashepherd-commit";

    private const long GiB = 1L << 30;

    private static readonly IReadOnlyDictionary<string, string> GitEnvironment = new Dictionary<string, string>
    {
        ["GIT_TERMINAL_PROMPT"] = "0", // nobody could answer
    };

    public EngineDefinition Engine => engine;

    public string Url => url ?? engine.Url;

    public async Task<SourceState> InspectAsync(string directory, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(directory) || !Directory.EnumerateFileSystemEntries(directory).Any())
            return new SourceState(SourceKind.Missing);
        var installation = engine.Locate(directory);
        // Without its own .git the directory may belong to another repository.
        if (!engine.IsSource(directory) || !Path.Exists(Path.Combine(directory, ".git")))
        {
            return new SourceState(installation.HasServer ? SourceKind.Binaries : SourceKind.Other)
            {
                HasBinaries = installation.IsComplete,
                Version = await VersionAsync(directory, installation, cancellationToken).ConfigureAwait(false),
            };
        }

        var status = await GitAsync(directory, cancellationToken, "status", "--porcelain=v2", "--branch",
            "--untracked-files=no").ConfigureAwait(false);
        if (status is null)
            return new SourceState(SourceKind.Other) { HasBinaries = installation.HasServer };
        var state = ParseStatus(status);
        if (state.Upstream is not null)
        {
            var remote = (await GitAsync(directory, cancellationToken, "config", $"branch.{state.Branch}.remote")
                .ConfigureAwait(false))?.Trim();
            state = state with { Remote = remote };
            if (!string.IsNullOrEmpty(remote)
                && await GitAsync(directory, cancellationToken, "remote", "get-url", remote).ConfigureAwait(false) is { } address)
                state = state with { RemoteUrl = WithoutCredentials(address.Trim()) };
        }
        return state with
        {
            HasBinaries = installation.IsComplete,
            IsBuildIncomplete = File.Exists(Marker(directory)),
            Version = await VersionAsync(directory, installation, cancellationToken).ConfigureAwait(false),
        };
    }

    /// <summary>Downloads into a directory that does not exist or is empty.</summary>
    public async Task CloneAsync(string directory, Action<string> output, CancellationToken cancellationToken)
    {
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
            throw new SourceException(SourceError.NotEmpty, directory);
        RequireTools("git");
        RequireSpace(directory, engine.CloneGiB);
        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)))!;
        Directory.CreateDirectory(parent);
        // All commits are needed for the build number; the old file contents are not.
        await RunAsync(parent, output, cancellationToken, GitEnvironment, "git", "clone", "--filter=blob:none",
            "--progress", Url, directory).ConfigureAwait(false);
        EnsureScript(directory);
    }

    /// <summary>Asks the remote repository for new commits; the files stay as they are.</summary>
    public async Task FetchAsync(string directory, Action<string> output, CancellationToken cancellationToken)
    {
        RequireTools("git");
        var state = await InspectAsync(directory, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(state.Remote))
            throw new SourceException(SourceError.Blocked);
        await RunAsync(directory, output, cancellationToken, GitEnvironment, "git", "fetch", "--progress", state.Remote)
            .ConfigureAwait(false);
    }

    /// <summary>Moves the checked out branch to its remote branch, as of the last fetch.</summary>
    public async Task UpdateAsync(string directory, Action<string> output, CancellationToken cancellationToken)
    {
        var state = await InspectAsync(directory, cancellationToken).ConfigureAwait(false);
        if (!state.CanUpdate)
            throw new SourceException(SourceError.Blocked);
        await RunAsync(directory, output, cancellationToken, GitEnvironment, "git", "-c", "merge.autoStash=false",
            "merge", "--ff-only", "--progress", "@{upstream}").ConfigureAwait(false);
    }

    /// <summary>What a build needs, to be known before something is downloaded or updated for it.</summary>
    public void CheckPrerequisites(string directory)
    {
        RequireTools(engine.BuildTools);
        ThrowIfInUse(engine.Locate(directory).BinDirectory);
    }

    /// <summary>Builds with the script of the engine, which is written when it does not exist.</summary>
    public async Task BuildAsync(string directory, Action<string> output, CancellationToken cancellationToken)
    {
        CheckPrerequisites(directory);
        var installation = engine.Locate(directory);
        if (!installation.HasServer)
            RequireSpace(directory, engine.BuildGiB);

        using var building = await gate.BeginBuildAsync(installation.BinDirectory, cancellationToken).ConfigureAwait(false);
        ThrowIfInUse(installation.BinDirectory); // again, as nothing new can start now

        EnsureScript(directory);
        // Read before the build, which may take long: the commit that is built.
        var head = (await GitAsync(directory, cancellationToken, "rev-parse", "HEAD").ConfigureAwait(false))?.Trim();
        var marker = Marker(directory);
        Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
        await File.WriteAllTextAsync(marker, "", cancellationToken).ConfigureAwait(false);
        var environment = new Dictionary<string, string>
        {
            // The script does not say how many jobs to run; make would run one.
            ["CMAKE_BUILD_PARALLEL_LEVEL"] = Math.Max(1, Environment.ProcessorCount - 2).ToString(),
            ["GIT_TERMINAL_PROMPT"] = "0",
        };
        // -e: without it the old configuration would be built after a failed one.
        await RunAsync(directory, output, cancellationToken, environment, "nice", "bash", "-e", engine.ScriptName)
            .ConfigureAwait(false);
        if (!installation.IsComplete)
            throw new SourceException(SourceError.NoBinaries, installation.BinDirectory);
        if (!engine.HasVersionOption && !string.IsNullOrEmpty(head))
            await File.WriteAllTextAsync(CommitFile(directory), head + "\n", CancellationToken.None).ConfigureAwait(false);
        File.Delete(marker);
    }

    internal static SourceState ParseStatus(string status)
    {
        var state = new SourceState(SourceKind.Repository);
        foreach (var line in status.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split(' ');
            state = parts switch
            {
                ["#", "branch.oid", var head] => state with { Head = head },
                ["#", "branch.head", var branch] => state with { Branch = branch },
                ["#", "branch.ab", var ahead, var behind] => state with
                {
                    Ahead = Math.Abs(int.Parse(ahead)),
                    Behind = Math.Abs(int.Parse(behind)),
                },
                ["#", "branch.upstream", var upstream] => state with { Upstream = upstream },
                ["#", ..] => state,
                _ => state with { Modified = state.Modified + 1 },
            };
        }
        // Without it the remote branch does not exist (any more).
        return status.Contains("# branch.ab ", StringComparison.Ordinal) ? state : state with { Upstream = null };
    }

    internal static string WithoutCredentials(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.UserInfo.Length > 0
            ? address.Replace(uri.UserInfo + "@", "", StringComparison.Ordinal)
            : address;

    /// <summary>The programs that run from the directory, whoever started them.</summary>
    private static List<string> RunningPrograms(string directory)
    {
        var result = new List<string>();
        var prefix = ResolveLink(directory) + Path.DirectorySeparatorChar;
        foreach (var process in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(process), out var pid))
                continue;
            try
            {
                var target = File.ResolveLinkTarget(Path.Combine(process, "exe"), returnFinalTarget: false)?.FullName;
                if (target?.StartsWith(prefix, StringComparison.Ordinal) == true)
                    result.Add($"{Path.GetFileName(target)} ({pid})");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // ended, or of another user
            }
        }
        return result;
    }

    private static string ResolveLink(string directory)
    {
        // The kernel reports real paths; any part of the path can be a link.
        var resolved = "/";
        foreach (var part in Path.GetFullPath(directory).Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var path = Path.Combine(resolved, part);
            resolved = Directory.Exists(path) ? Directory.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path : path;
        }
        return resolved;
    }

    private string Marker(string directory) => Path.Combine(directory, engine.BuildDirectory, MarkerName);

    private string CommitFile(string directory) => Path.Combine(directory, engine.BuildDirectory, CommitName);

    private void EnsureScript(string directory)
    {
        var script = Path.Combine(directory, engine.ScriptName);
        if (Path.Exists(script))
            return;
        File.WriteAllText(script, engine.DefaultScript);
        File.SetUnixFileMode(script, File.GetUnixFileMode(script) | UnixFileMode.UserExecute);
    }

    private static void ThrowIfInUse(string binDirectory)
    {
        if (RunningPrograms(binDirectory) is { Count: > 0 } running)
            throw new SourceException(SourceError.InUse, string.Join(", ", running));
    }

    private static void RequireTools(params IReadOnlyList<string> names)
    {
        var path = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries);
        var missing = names.Where(n => !path.Any(p => File.Exists(Path.Combine(p, n)))).ToList();
        if (missing.Count > 0)
            throw new SourceException(SourceError.MissingTools, string.Join(", ", missing));
    }

    private static void RequireSpace(string directory, int gib)
    {
        var existing = Path.GetFullPath(directory);
        while (!Directory.Exists(existing) && Path.GetDirectoryName(existing) is { } parent)
            existing = parent;
        if (new DriveInfo(existing).AvailableFreeSpace < gib * GiB)
            throw new SourceException(SourceError.DiskSpace, gib.ToString());
    }

    private async Task<LlamaVersion?> VersionAsync(string directory, IEngineInstallation installation,
        CancellationToken cancellationToken)
    {
        if (!installation.HasServer)
            return null;
        if (!engine.HasVersionOption)
            return ReadCommit(directory);
        try
        {
            var result = await tools.RunAsync(installation.Server, ["--version"], cancellationToken).ConfigureAwait(false);
            return LlamaVersion.Parse(result.StandardOutput + "\n" + result.StandardError);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <summary>The commit that a build of an engine without <c>--version</c> was made from.</summary>
    private LlamaVersion? ReadCommit(string directory)
    {
        try
        {
            var commit = File.Exists(CommitFile(directory)) ? File.ReadAllText(CommitFile(directory)).Trim() : "";
            return commit.Length > 0 ? new LlamaVersion(commit[..Math.Min(9, commit.Length)], commit) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <returns>The output; <c>null</c> when git fails.</returns>
    private async Task<string?> GitAsync(string directory, CancellationToken cancellationToken, params string[] arguments)
    {
        try
        {
            var result = await tools.RunAsync("git", ["--no-optional-locks", "-C", directory, .. arguments],
                cancellationToken).ConfigureAwait(false);
            return result.ExitCode == 0 ? result.StandardOutput : null;
        }
        catch (Exception ex) when (ex is TimeoutException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private async Task RunAsync(string workingDirectory, Action<string> output, CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string> environment, string fileName, params string[] arguments)
    {
        var text = CommandLine.Join([fileName, .. arguments]);
        output("$ " + text);
        var exitCode = await commands.RunAsync(fileName, arguments, workingDirectory, environment, output,
            cancellationToken).ConfigureAwait(false);
        if (exitCode != 0)
            throw new SourceException(SourceError.CommandFailed, $"{text} ({exitCode})");
    }
}
