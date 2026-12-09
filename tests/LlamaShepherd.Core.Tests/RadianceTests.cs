using LlamaShepherd.Core.Devices;
using LlamaShepherd.Core.Gguf;
using LlamaShepherd.Core.Launch;
using LlamaShepherd.Core.Runtime;
using LlamaShepherd.Core.Settings;
using LlamaShepherd.Core.Source;

namespace LlamaShepherd.Core.Tests;

public sealed class RadianceTests : IDisposable
{
    private static readonly LaunchProfile Profile = new()
    {
        ModelPath = "/models/My Model-Q4_K_M.gguf",
        Engine = Engine.Radiance,
        Devices = ["Vulkan0", "Vulkan1"],
        ContextSize = 65536,
        Parallel = 2,
        BatchSize = 2048,
        CacheTypeK = "q8_0",
        Temperature = 0.6,
        TopK = 20,
        TopP = 0.95,
        Host = "0.0.0.0",
        Port = 8081,
    };

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void The_config_holds_what_radiance_knows()
    {
        var yaml = RadianceConfig.Build(Profile, "/cache/m.rad", new RadianceOptions([1, 0], 512, 4096));

        Assert.Equal("""
            server:
              host: "0.0.0.0"
              port: 8081
            memory:
              gpu-headroom-mib: 512
              host-headroom-mib: 4096
            cards: [1, 0]
            models:
              "My Model-Q4_K_M":
                model: "/cache/m.rad"
                tp: 2
                max-model-len: 65536
                max-num-seqs: 2
                max-num-batched-tokens: 2048
                kv-cache-dtype: i8
                temp: 0.6
                top-k: 20
                top-p: 0.95

            """.ReplaceLineEndings("\n"), yaml.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void The_api_key_stays_out_of_the_file()
    {
        var profile = Profile with { ApiKey = "secret", Alias = " coder ", Reasoning = "off", RadianceYaml = "placement: expert_tiered\n\n  # note" };
        var yaml = RadianceConfig.Build(profile, "/m.gguf", new RadianceOptions([], 96, 4096));

        Assert.DoesNotContain("secret", yaml);
        Assert.Contains("  api-key-env: RADIANCE_API_KEY\n", yaml);
        Assert.Contains("  \"coder\":\n", yaml);
        Assert.Contains("    chat-template-kwargs: {enable_thinking: false}\n", yaml);
        Assert.Contains("    placement: expert_tiered\n      # note\n", yaml);
        Assert.DoesNotContain("cards:", yaml); // all cards
        Assert.Contains("    tp: 1\n", yaml);
    }

    [Theory]
    [InlineData("f16", "bf16")]
    [InlineData("bf16", "bf16")]
    [InlineData("q8_0", "i8")]
    [InlineData("q5_1", "i6r")]
    [InlineData("q4_0", "i4r")]
    public void Maps_the_cache_types(string llama, string radiance) =>
        Assert.Equal(radiance, RadianceConfig.KvCacheType(llama));

    [Fact]
    public void Reads_the_hip_order_from_the_kfd_topology()
    {
        var topology = Path.Combine(_temp.Path, "nodes");
        Node(0, "cpu_cores_count 16\nsimd_count 0\nlocation_id 0\ndomain 0\n");
        Node(2, "simd_count 64\nlocation_id 1280\ndomain 0\n"); // 05:00.0
        Node(1, "simd_count 128\nlocation_id 768\ndomain 0\n"); // 03:00.0
        Node(10, "simd_count 32\nlocation_id 2048\ndomain 1\n"); // after 2, not after 1

        var order = HipDevices.PciAddresses(topology);
        Assert.Equal(["0000:03:00.0", "0000:05:00.0", "0001:08:00.0"], order);
        Assert.Equal([1, 0], HipDevices.Indexes(["0000:05:00.0", "0000:03:00.0"], order));
        Assert.Null(HipDevices.Indexes(["0000:05:00.0", null], order));
        Assert.Null(HipDevices.Indexes(["0000:09:00.0"], order));
        Assert.Empty(HipDevices.PciAddresses(Path.Combine(_temp.Path, "none")));

        void Node(int number, string properties)
        {
            Directory.CreateDirectory(Path.Combine(topology, number.ToString()));
            File.WriteAllText(Path.Combine(topology, number.ToString(), "properties"), properties);
        }
    }

    [Fact]
    public void Only_quantized_models_are_converted()
    {
        var f16 = GgufReader.Read(TestGguf.Model().Tensor("a", 64, type: 1, bytes: 128).Tensor("b", 64).Write(_temp.Path, "f16.gguf"));
        var q4 = GgufReader.Read(TestGguf.Model().Tensor("a", 64).Tensor("b", 256, type: 12, bytes: 144).Write(_temp.Path, "q4.gguf"));
        Assert.False(RadConversion.IsNeeded(f16.Tensors));
        Assert.True(RadConversion.IsNeeded(q4.Tensors));
    }

    [Fact]
    public async Task Converts_once_and_keeps_the_result()
    {
        var gguf = TestGguf.Model().Tensor("a", 256, type: 12, bytes: 144).Write(_temp.Path, "m.gguf");
        var radiance = FakeRadiance("""
            #!/bin/sh
            echo "converting $1"
            echo "$RADIANCE_HOME" > "$3"
            """);
        var conversion = new RadConversion(new CommandRunner(), Path.Combine(_temp.Path, "cache"));
        var log = new List<string>();

        Assert.False(conversion.IsCached(gguf));
        var path = await conversion.ConvertAsync(radiance, gguf, log.Add, CancellationToken.None);

        Assert.Equal(conversion.CachePath(gguf), path);
        Assert.StartsWith(Path.Combine(_temp.Path, "cache", "m-"), path);
        Assert.Equal(radiance.Home + "\n", File.ReadAllText(path));
        Assert.Contains("converting " + gguf, log);
        Assert.True(conversion.IsCached(gguf));
        Assert.True(conversion.Size() > 0);

        File.Delete(radiance.Converter); // not needed again
        Assert.Equal(path, await conversion.ConvertAsync(radiance, gguf, log.Add, CancellationToken.None));

        // Another content is another file.
        File.SetLastWriteTimeUtc(gguf, DateTime.UtcNow.AddMinutes(1));
        Assert.NotEqual(path, conversion.CachePath(gguf));

        conversion.Clear([]);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task A_failed_conversion_leaves_nothing_behind()
    {
        var gguf = TestGguf.Model().Tensor("a", 256, type: 12, bytes: 144).Write(_temp.Path, "m.gguf");
        var radiance = FakeRadiance("#!/bin/sh\necho half > \"$3\"\nexit 3\n");
        var conversion = new RadConversion(new CommandRunner(), Path.Combine(_temp.Path, "cache"));

        var error = await Assert.ThrowsAsync<ConversionException>(
            () => conversion.ConvertAsync(radiance, gguf, _ => { }, CancellationToken.None));
        Assert.Contains("3", error.Message);
        Assert.Empty(Directory.EnumerateFiles(conversion.Directory));
    }

    [Fact]
    public async Task The_launch_writes_a_private_config_and_passes_the_key_in_the_environment()
    {
        var radiance = FakeRadiance("#!/bin/sh\n");
        var conversion = new RadConversion(new CommandRunner(), Path.Combine(_temp.Path, "cache"));
        var profile = Profile with { ModelPath = Path.Combine(_temp.Path, "f16.gguf"), ApiKey = "secret" };
        var launch = ServerLaunch.Radiance(radiance, profile, new RadianceOptions([0], 512, 4096), conversion,
            convert: false, Path.Combine(_temp.Path, "run"));

        Assert.False(launch.Prepares);
        Assert.Equal(radiance.Server, launch.Server);
        var command = await launch.PrepareAsync(_ => { }, CancellationToken.None);

        var config = Path.Combine(_temp.Path, "run", "radiance-8081.yaml");
        Assert.Equal(["--config", config], command.Arguments);
        Assert.Equal("secret", command.Environment[RadianceConfig.ApiKeyVariable]);
        Assert.Equal(radiance.Home, command.Environment["RADIANCE_HOME"]);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(config));
        Assert.Contains($"model: \"{profile.ModelPath}\"", File.ReadAllText(config));
        Assert.DoesNotContain("secret", File.ReadAllText(config));
    }

    [Fact]
    public void Finds_the_binaries_of_a_source_tree_and_of_an_installation()
    {
        var source = Path.Combine(_temp.Path, "radiance");
        Assert.Equal(Path.Combine(source, "build/bin"), RadianceInstallation.Locate(source).BinDirectory);
        Directory.CreateDirectory(Path.Combine(source, "core"));
        Directory.CreateDirectory(Path.Combine(source, "libquant"));
        File.WriteAllText(Path.Combine(source, "CMakeLists.txt"), "");
        Assert.True(EngineDefinition.Radiance.IsSource(source));
        Assert.False(EngineDefinition.LlamaCpp.IsSource(source));
        Assert.Equal(source, RadianceInstallation.Normalize(Path.Combine(source, "build/bin")));
        Assert.Equal(source, RadianceInstallation.Normalize(Path.Combine(source, "build") + "/"));
        Assert.Null(RadianceInstallation.Locate(source).Home);

        var prefix = Path.Combine(_temp.Path, "opt");
        Directory.CreateDirectory(Path.Combine(prefix, "bin"));
        File.WriteAllText(Path.Combine(prefix, "bin", "radiance"), "");
        Assert.Equal(Path.Combine(prefix, "bin"), RadianceInstallation.Locate(prefix).BinDirectory);
        Assert.False(RadianceInstallation.Locate(prefix).IsComplete);
    }

    [Fact]
    public void Earlier_settings_start_with_llama_cpp_and_a_place_for_radiance()
    {
        var path = Path.Combine(_temp.Path, "settings.json");
        File.WriteAllText(path, """
            { "LlamaDirectory": "/llama", "Profiles": { "/m/a.gguf": { "ModelPath": "/m/a.gguf" } } }
            """);
        var store = new SettingsStore(path, _temp.Path);
        Assert.Equal(Engine.LlamaCpp, store.Current.Profiles["/m/a.gguf"].Engine);
        Assert.Equal(Path.Combine(_temp.Path, "Develop/GitHub/radiance"), store.Current.RadianceDirectory);

        store.Update(s => s with
        {
            Profiles = new Dictionary<string, LaunchProfile> { ["/m/a.gguf"] = new() { ModelPath = "/m/a.gguf", Engine = Engine.Radiance } },
        });
        Assert.Equal(Engine.Radiance, new SettingsStore(path, _temp.Path).Current.Profiles["/m/a.gguf"].Engine);
        Assert.DoesNotContain("IsRadiance", File.ReadAllText(path));
    }

    /// <summary>A build tree whose rad-convert runs the script.</summary>
    private RadianceInstallation FakeRadiance(string converter)
    {
        var build = Path.Combine(_temp.Path, "radiance", "build");
        Directory.CreateDirectory(Path.Combine(build, "bin"));
        Directory.CreateDirectory(Path.Combine(build, "radiance_home"));
        var radiance = new RadianceInstallation(Path.Combine(build, "bin"));
        File.WriteAllText(radiance.Server, "#!/bin/sh\n");
        File.WriteAllText(radiance.Converter, converter.ReplaceLineEndings("\n") + "\n");
        File.SetUnixFileMode(radiance.Converter, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return radiance;
    }
}
