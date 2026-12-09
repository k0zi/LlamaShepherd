using System.Diagnostics;
using System.Text.RegularExpressions;

namespace LlamaShepherd.Core.Launch;

/// <summary>The llama.cpp binaries of one directory.</summary>
public sealed record LlamaInstallation(string BinDirectory) : IEngineInstallation
{
    /// <summary>Directory below the source that <c>build_vulkan.sh</c> builds into.</summary>
    public const string BuildDirectory = "build_vulkan";

    public string Server => Path.Combine(BinDirectory, "llama-server");

    public string FitParams => Path.Combine(BinDirectory, "llama-fit-params");

    public bool HasServer => File.Exists(Server);

    public bool HasFitParams => File.Exists(FitParams);

    public bool IsComplete => HasServer && HasFitParams;

    /// <summary>
    /// Changes with every build. The executables are small wrappers that are often not linked again, so the libraries
    /// next to them count too.
    /// </summary>
    public long BuildStamp
    {
        get
        {
            try
            {
                return Directory.Exists(BinDirectory)
                    ? new DirectoryInfo(BinDirectory).EnumerateFiles()
                        .Where(f => f.Name.StartsWith("llama-", StringComparison.Ordinal)
                            || f.Name.Contains(".so", StringComparison.Ordinal))
                        .Select(f => f.LastWriteTimeUtc.Ticks)
                        .DefaultIfEmpty()
                        .Max()
                    : 0;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return 0;
            }
        }
    }

    /// <summary>The directory has the source of llama.cpp.</summary>
    public static bool IsSource(string directory) =>
        File.Exists(Path.Combine(directory, "CMakeLists.txt")) && Directory.Exists(Path.Combine(directory, "ggml"));

    /// <summary>
    /// The binaries that belong to a chosen directory: the build directory of a source tree (also of one that is not
    /// downloaded yet), or the directory of a finished build.
    /// </summary>
    public static LlamaInstallation Locate(string directory)
    {
        if (!IsSource(directory))
        {
            foreach (var candidate in (string[])[directory, Path.Combine(directory, "bin")])
            {
                if (new LlamaInstallation(candidate) is { HasServer: true } found)
                    return found;
            }
        }
        return new LlamaInstallation(Path.Combine(directory, BuildDirectory, "bin"));
    }

    /// <summary>The source directory, when its build directory was chosen.</summary>
    public static string Normalize(string directory)
    {
        var path = Path.TrimEndingDirectorySeparator(directory);
        if (Path.GetFileName(path) == "bin" && Path.GetFileName(Path.GetDirectoryName(path)) == BuildDirectory)
            path = Path.GetDirectoryName(path)!;
        return Path.GetFileName(path) == BuildDirectory && Path.GetDirectoryName(path) is { } parent && IsSource(parent)
            ? parent
            : Path.TrimEndingDirectorySeparator(directory);
    }

    /// <summary>
    /// Removes everything from the environment that would silently change the command line: <c>LLAMA_ARG_*</c> are
    /// options of their own, and <c>GGML_VK_VISIBLE_DEVICES</c> (or <c>HIP_VISIBLE_DEVICES</c> for radiance) hides and
    /// renumbers the devices named by <c>--device</c> (or <c>cards</c>).
    /// </summary>
    public static void CleanEnvironment(ProcessStartInfo info)
    {
        var remove = info.Environment.Keys
            .Where(k => k.StartsWith("LLAMA_ARG_", StringComparison.Ordinal)
                || k is "GGML_VK_VISIBLE_DEVICES" or "CUDA_VISIBLE_DEVICES" or "HIP_VISIBLE_DEVICES"
                    or "ROCR_VISIBLE_DEVICES" or "LLAMA_API_KEY" or "MTMD_BACKEND_DEVICE" or "RADIANCE_API_KEY")
            .ToList();
        foreach (var key in remove)
            info.Environment.Remove(key);
        info.Environment["GGML_NO_BACKTRACE"] = "1"; // a crash would start gdb otherwise
    }
}

/// <summary>What <c>llama-server --version</c> tells.</summary>
/// <param name="Commit">Abbreviated commit; <c>null</c> when the build does not know it.</param>
public sealed partial record LlamaVersion(string Text, string? Commit)
{
    // "version: 9765 (39d825f6e)", newer builds "version: 0.9.0 (build 12345, commit 2a4daf0e0)"
    [GeneratedRegex(@"^version: (.+?)\s*$", RegexOptions.Multiline)]
    private static partial Regex VersionLine();

    [GeneratedRegex(@"\((?:build \d+, commit )?([0-9a-f]{6,40})\)")]
    private static partial Regex CommitPart();

    public static LlamaVersion? Parse(string output)
    {
        if (VersionLine().Match(output) is not { Success: true } line)
            return null;
        var text = line.Groups[1].Value;
        return new LlamaVersion(text, CommitPart().Match(text) is { Success: true } m ? m.Groups[1].Value : null);
    }
}
