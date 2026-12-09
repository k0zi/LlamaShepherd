namespace LlamaShepherd.Core.Launch;

/// <summary>The radiance binaries of one directory.</summary>
public sealed record RadianceInstallation(string BinDirectory) : IEngineInstallation
{
    /// <summary>Directory below the source that <c>build_radiance.sh</c> builds into.</summary>
    public const string BuildDirectory = "build";

    public string Server => Path.Combine(BinDirectory, "radiance");

    /// <summary>Packs a checkpoint (also a GGUF) into a <c>.rad</c> container.</summary>
    public string Converter => Path.Combine(BinDirectory, "rad-convert");

    public bool HasServer => File.Exists(Server);

    public bool HasConverter => File.Exists(Converter);

    public bool IsComplete => HasServer && HasConverter;

    /// <summary>
    /// The plugins of a build tree, for <c>RADIANCE_HOME</c>; <c>null</c> for an installation, which knows its own.
    /// </summary>
    public string? Home =>
        Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(BinDirectory)) ?? "", "radiance_home") is var home
        && Directory.Exists(home)
            ? home
            : null;

    /// <summary>The directory has the source of radiance.</summary>
    public static bool IsSource(string directory) =>
        File.Exists(Path.Combine(directory, "CMakeLists.txt")) && Directory.Exists(Path.Combine(directory, "core"))
        && Directory.Exists(Path.Combine(directory, "libquant"));

    /// <summary>
    /// The binaries that belong to a chosen directory: the build directory of a source tree (also of one that is not
    /// downloaded yet), or an installation (its prefix or its bin directory).
    /// </summary>
    public static RadianceInstallation Locate(string directory)
    {
        if (!IsSource(directory))
        {
            foreach (var candidate in (string[])[directory, Path.Combine(directory, "bin")])
            {
                if (new RadianceInstallation(candidate) is { HasServer: true } found)
                    return found;
            }
        }
        return new RadianceInstallation(Path.Combine(directory, BuildDirectory, "bin"));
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
}
