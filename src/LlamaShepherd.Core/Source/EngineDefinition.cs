using LlamaShepherd.Core.Launch;

namespace LlamaShepherd.Core.Source;

/// <summary>What differs between the engines whose source can be downloaded, updated and built.</summary>
/// <param name="Name">One of <see cref="Engine"/>.</param>
/// <param name="FolderName">Name of the directory that is created in a chosen one that has other things in it.</param>
/// <param name="ScriptName">The build script in the source directory; it is written when it does not exist.</param>
/// <param name="BuildDirectory">Where the script builds to, below the source.</param>
/// <param name="BuildTools">Programs the download and the build need.</param>
/// <param name="HasVersionOption">The server tells its version with <c>--version</c>; otherwise the commit of the last
/// build is written to a file.</param>
public sealed record EngineDefinition(
    string Name,
    string Url,
    string FolderName,
    string ScriptName,
    string DefaultScript,
    string BuildDirectory,
    IReadOnlyList<string> BuildTools,
    int CloneGiB,
    int BuildGiB,
    bool HasVersionOption,
    Func<string, bool> IsSource,
    Func<string, IEngineInstallation> Locate,
    Func<string, string> Normalize)
{
    public static EngineDefinition LlamaCpp { get; } = new(
        Engine.LlamaCpp,
        "https://github.com/ggml-org/llama.cpp.git",
        "llama.cpp",
        "build_vulkan.sh",
        // llama.cpp does not contain the script, and ignores it (/build*).
        "cmake -B build_vulkan -DGGML_VULKAN=ON\ncmake --build build_vulkan --config Release\n",
        LlamaInstallation.BuildDirectory,
        ["git", "bash", "nice", "cmake", "g++", "make", "glslc"],
        CloneGiB: 4,
        BuildGiB: 2,
        HasVersionOption: true,
        LlamaInstallation.IsSource,
        LlamaInstallation.Locate,
        LlamaInstallation.Normalize);

    public static EngineDefinition Radiance { get; } = new(
        Engine.Radiance,
        "https://codeberg.org/StillDeadcode/radiance.git",
        "radiance",
        "build_radiance.sh",
        // Its own build.sh also runs the tests. radiance ignores /build*/, but not the script.
        "cmake -S . -B build -G Ninja -DCMAKE_BUILD_TYPE=Release\ncmake --build build\n",
        RadianceInstallation.BuildDirectory,
        ["git", "bash", "nice", "cmake", "ninja", "hipcc"],
        CloneGiB: 1,
        BuildGiB: 4,
        HasVersionOption: false,
        RadianceInstallation.IsSource,
        RadianceInstallation.Locate,
        RadianceInstallation.Normalize);

    public static IReadOnlyList<EngineDefinition> All { get; } = [LlamaCpp, Radiance];

    public static EngineDefinition Of(string engine) => All.FirstOrDefault(d => d.Name == engine) ?? LlamaCpp;
}
