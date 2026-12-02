using LlamaShepherd.Core.Launch;
using LlamaShepherd.Core.Settings;

namespace LlamaShepherd.Core.Tests;

public sealed class InstallationTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("llamashepherd-home").FullName;

    private string Source => Path.Combine(_home, "Develop/GitHub/llama.cpp");

    public void Dispose() => Directory.Delete(_home, recursive: true);

    [Fact]
    public void Finds_the_binaries()
    {
        Assert.Equal(Path.Combine(Source, "build_vulkan/bin"), LlamaInstallation.Locate(Source).BinDirectory);
        CreateSource();
        Create(Path.Combine(Source, "bin/llama-server")); // an old build in another place does not count
        Assert.Equal(Path.Combine(Source, "build_vulkan/bin"), LlamaInstallation.Locate(Source).BinDirectory);

        Create(Path.Combine(_home, "Apps/llama.cpp/bin/llama-server"));
        var expected = Path.Combine(_home, "Apps/llama.cpp/bin");
        Assert.Equal(expected, LlamaInstallation.Locate(expected).BinDirectory);
        Assert.Equal(expected, LlamaInstallation.Locate(Path.Combine(_home, "Apps/llama.cpp")).BinDirectory);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/")]
    [InlineData("/build_vulkan")]
    [InlineData("/build_vulkan/bin")]
    public void The_build_directory_stands_for_the_source(string suffix)
    {
        CreateSource();
        Assert.Equal(Source, LlamaInstallation.Normalize(Source + suffix));
        Assert.Equal("/x/build_vulkan/bin", LlamaInstallation.Normalize("/x/build_vulkan/bin"));
    }

    [Fact]
    public void The_stamp_changes_with_a_library()
    {
        var bin = Path.Combine(_home, "bin");
        Create(Path.Combine(bin, "llama-fit-params"));
        Create(Path.Combine(bin, "libllama.so.1"));
        var llama = new LlamaInstallation(bin);
        var before = llama.BuildStamp;
        File.SetLastWriteTimeUtc(Path.Combine(bin, "libllama.so.1"), DateTime.UtcNow.AddMinutes(1));
        Assert.NotEqual(before, llama.BuildStamp);
        Assert.Equal(0, new LlamaInstallation(bin + "-none").BuildStamp);
    }

    [Fact]
    public void Settings_of_the_earlier_version_move_to_the_source()
    {
        var old = Path.Combine(_home, "Apps/llama.cpp/bin");
        Create(Path.Combine(old, "llama-server"));
        var path = Path.Combine(_home, "settings.json");
        File.WriteAllText(path, $$"""
            { "ModelDirectories": ["/models"], "LlamaBinDirectory": "{{old}}", "GpuReserveMiB": 777,
              "Profiles": { "/models/a.gguf": { "ModelPath": "/models/a.gguf", "ContextSize": 4096 } } }
            """);
        Assert.Equal(old, new SettingsStore(path, _home).Current.LlamaDirectory); // no source: keeps what works

        CreateSource();
        var store = new SettingsStore(path, _home);
        Assert.Equal(Source, store.Current.LlamaDirectory);
        Assert.Equal(777, store.Current.GpuReserveMiB);
        Assert.Equal(4096, store.Current.Profiles["/models/a.gguf"].ContextSize);

        store.Update(s => s with { GpuReserveMiB = 1 });
        Assert.DoesNotContain("LlamaBinDirectory", File.ReadAllText(path));

        store.Update(s => s with { LlamaDirectory = old }); // a choice is kept
        Assert.Equal(old, new SettingsStore(path, _home).Current.LlamaDirectory);
    }

    [Fact]
    public void Without_anything_the_source_is_where_it_will_be_downloaded_to() =>
        Assert.Equal(Source, new SettingsStore(Path.Combine(_home, "none.json"), _home).Current.LlamaDirectory);

    private void CreateSource()
    {
        Create(Path.Combine(Source, "CMakeLists.txt"));
        Directory.CreateDirectory(Path.Combine(Source, "ggml"));
    }

    private static void Create(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
    }
}
