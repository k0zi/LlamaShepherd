using LlamaShepherd.Core.Launch;

namespace LlamaShepherd.Core.Source;

/// <summary>
/// Downloads, updates and builds the source of llama.cpp. An update only moves the checked out branch forward to its
/// remote branch; nothing of the user is ever stashed, reset or overwritten.
/// </summary>
/// <param name="url">Repository to download from.</param>
public sealed class LlamaSource(IToolRunner tools, ICommandRunner commands, BuildGate gate,
    string url = LlamaSource.OfficialUrl)
{
    public const string OfficialUrl = "https://github.com/ggml-org/llama.cpp.git";

    public const string ScriptName = "build_vulkan.sh";

    // llama.cpp does not contain the script, and ignores it (/build*).
    internal const string DefaultScript =
        "cmake -B build_vulkan -DGGML_VULKAN=ON\ncmake --build build_vulkan --config Release\n";

    private const string MarkerName = ".llamashepherd-building";

    private const long GiB = 1L << 30;
    private const int CloneGiB = 4;
    private const int BuildGiB = 2;

    private static readonly IReadOnlyDictionary<string, string> GitEnvironment = new Dictionary<string, string>
    {
        ["GIT_TERMINAL_PROMPT"] = "0", // nobody could answer
    };

    public string Url => url;

    public async Task<LlamaSourceState> InspectAsync(string directory, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(directory) || !Directory.EnumerateFileSystemEntries(directory).Any())
            return new LlamaSourceState(SourceKind.Missing);
        var llama = LlamaInstallation.Locate(directory);
        // Without its own .git the directory may belong to another repository.
        if (!LlamaInstallation.IsSource(directory) || !Path.Exists(Path.Combine(directory, ".git")))
        {
            return new LlamaSourceState(llama.HasServer ? SourceKind.Binaries : SourceKind.Other)
            {
                HasBinaries = llama is { HasServer: true, HasFitParams: true },
                Version = await VersionAsync(llama, cancellationToken).ConfigureAwait(false),
            };
        }

        var status = await GitAsync(directory, cancellationToken, "status", "--porcelain=v2", "--branch",
            "--untracked-files=no").ConfigureAwait(false);
        if (status is null)
            return new LlamaSourceState(SourceKind.Other) { HasBinaries = llama.HasServer };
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
            HasBinaries = llama is { HasServer: true, HasFitParams: true },
            IsBuildIncomplete = File.Exists(Marker(directory)),
            Version = await VersionAsync(llama, cancellationToken).ConfigureAwait(false),
        };
    }

    /// <summary>Downloads into a directory that does not exist or is empty.</summary>
    public async Task CloneAsync(string directory, Action<string> output, CancellationToken cancellationToken)
    {
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
            throw new SourceException(SourceError.NotEmpty, directory);
        RequireTools("git");
        RequireSpace(directory, CloneGiB);
        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)))!;
        Directory.CreateDirectory(parent);
        // All commits are needed for the build number; the old file contents are not.
        await RunAsync(parent, output, cancellationToken, GitEnvironment, "git", "clone", "--filter=blob:none",
            "--progress", url, directory).ConfigureAwait(false);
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
        RequireTools("git", "bash", "nice", "cmake", "g++", "make", "glslc");
        ThrowIfInUse(LlamaInstallation.Locate(directory).BinDirectory);
    }

    /// <summary>Builds with <c>build_vulkan.sh</c>, which is written when it does not exist.</summary>
    public async Task BuildAsync(string directory, Action<string> output, CancellationToken cancellationToken)
    {
        CheckPrerequisites(directory);
        var llama = LlamaInstallation.Locate(directory);
        if (!llama.HasServer)
            RequireSpace(directory, BuildGiB);

        using var building = await gate.BeginBuildAsync(llama.BinDirectory, cancellationToken).ConfigureAwait(false);
        ThrowIfInUse(llama.BinDirectory); // again, as nothing new can start now

        EnsureScript(directory);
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
        await RunAsync(directory, output, cancellationToken, environment, "nice", "bash", "-e", ScriptName)
            .ConfigureAwait(false);
        if (llama is not { HasServer: true, HasFitParams: true })
            throw new SourceException(SourceError.NoBinaries, llama.BinDirectory);
        File.Delete(marker);
    }

    internal static LlamaSourceState ParseStatus(string status)
    {
        var state = new LlamaSourceState(SourceKind.Repository);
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

    private static string Marker(string directory) =>
        Path.Combine(directory, LlamaInstallation.BuildDirectory, MarkerName);

    private static void EnsureScript(string directory)
    {
        var script = Path.Combine(directory, ScriptName);
        if (Path.Exists(script))
            return;
        File.WriteAllText(script, DefaultScript);
        File.SetUnixFileMode(script, File.GetUnixFileMode(script) | UnixFileMode.UserExecute);
    }

    private static void ThrowIfInUse(string binDirectory)
    {
        if (RunningPrograms(binDirectory) is { Count: > 0 } running)
            throw new SourceException(SourceError.InUse, string.Join(", ", running));
    }

    private static void RequireTools(params string[] names)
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

    private async Task<LlamaVersion?> VersionAsync(LlamaInstallation llama, CancellationToken cancellationToken)
    {
        if (!llama.HasServer)
            return null;
        try
        {
            var result = await tools.RunAsync(llama.Server, ["--version"], cancellationToken).ConfigureAwait(false);
            return LlamaVersion.Parse(result.StandardOutput + "\n" + result.StandardError);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or System.ComponentModel.Win32Exception)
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
