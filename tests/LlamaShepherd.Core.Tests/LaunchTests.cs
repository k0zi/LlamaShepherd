using LlamaShepherd.Core.Launch;
using LlamaShepherd.Core.Settings;

namespace LlamaShepherd.Core.Tests;

public sealed class LaunchTests
{
    private static readonly LaunchProfile Profile = new()
    {
        ModelPath = "/models/a b.gguf",
        Devices = ["Vulkan0", "Vulkan1"],
        TensorSplit = [51, 15],
    };

    [Fact]
    public void Server_always_pins_what_would_otherwise_depend_on_defaults()
    {
        var args = ArgumentBuilder.Server(Profile);

        AssertOption(args, "--device", "Vulkan0,Vulkan1");
        AssertOption(args, "--tensor-split", "51,15");
        AssertOption(args, "--fit", "off");
        AssertOption(args, "--parallel", "1");
        AssertOption(args, "--load-mode", "auto");
        Assert.Contains("--no-kv-unified", args);
        Assert.DoesNotContain("--no-mmap", args);
    }

    [Fact]
    public void One_device_needs_no_split()
    {
        var args = ArgumentBuilder.Server(Profile with { Devices = ["Vulkan0"], TensorSplit = [] });
        Assert.DoesNotContain("--tensor-split", args);
        Assert.DoesNotContain("--split-mode", args);
        AssertOption(args, "--n-gpu-layers", "all");
    }

    [Fact]
    public void No_device_runs_on_the_cpu()
    {
        var args = ArgumentBuilder.Server(Profile with { Devices = [], TensorSplit = [] });
        AssertOption(args, "--device", "none");
        AssertOption(args, "--n-gpu-layers", "0");
    }

    [Fact]
    public void Draft_and_projector_follow_the_selected_devices()
    {
        var args = ArgumentBuilder.Server(Profile with
        {
            Devices = ["Vulkan1"],
            TensorSplit = [],
            MmprojPath = "/m/mmproj.gguf",
            SpecType = SpeculativeType.DraftMtp,
            DraftModelPath = "/m/mtp.gguf",
        });
        AssertOption(args, "--mmproj-device", "Vulkan1");
        AssertOption(args, "--spec-draft-device", "Vulkan1");
        AssertOption(args, "--spec-type", "draft-mtp");
    }

    [Fact]
    public void Fit_params_gets_no_server_options()
    {
        var args = ArgumentBuilder.FitParams(Profile with { SpecType = SpeculativeType.DraftMtp, KvUnified = true });
        Assert.DoesNotContain("--spec-type", args);
        Assert.DoesNotContain("--kv-unified", args);
        Assert.DoesNotContain("--port", args);
        AssertOption(args, "--fit-print", "on");
    }

    [Fact]
    public void Quantized_v_cache_turns_flash_attention_on()
    {
        AssertOption(ArgumentBuilder.Server(Profile with { FlashAttention = "off" }), "--flash-attn", "on");
        AssertOption(ArgumentBuilder.Server(Profile with { FlashAttention = "off", CacheTypeV = "f16" }),
            "--flash-attn", "off");
    }

    [Fact]
    public void Api_key_is_not_on_the_command_line() =>
        Assert.DoesNotContain("secret", ArgumentBuilder.Server(Profile with { ApiKey = "secret" }));

    [Theory]
    [InlineData("--a 1 --b", new[] { "--a", "1", "--b" })]
    [InlineData("--x 'a b' \"c \\\" d\" e\\ f", new[] { "--x", "a b", "c \" d", "e f" })]
    [InlineData("--grammar ''", new[] { "--grammar", "" })]
    [InlineData("  ", new string[0])]
    public void Splits_like_a_shell(string text, string[] expected) => Assert.Equal(expected, CommandLine.Split(text));

    [Fact]
    public void Join_and_split_are_inverse()
    {
        string[] args = ["--model", "/a b/c'd.gguf", "", "x"];
        Assert.Equal(args, CommandLine.Split(CommandLine.Join(args)));
    }

    [Fact]
    public void Settings_are_saved_for_the_user_only()
    {
        using var dir = new TempDirectory();
        var path = Path.Combine(dir.Path, "sub", "settings.json");
        new SettingsStore(path).Update(s => s with
        {
            Profiles = new Dictionary<string, LaunchProfile> { ["m"] = Profile },
            SelectedDevices = ["Vulkan1"],
        });

        var loaded = new SettingsStore(path).Current;

        Assert.Equal(["Vulkan1"], loaded.SelectedDevices!);
        Assert.Equal([51, 15], loaded.Profiles["m"].TensorSplit);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
    }

    [Fact]
    public void Damaged_settings_are_kept_and_replaced()
    {
        using var dir = new TempDirectory();
        var path = Path.Combine(dir.Path, "settings.json");
        File.WriteAllText(path, "{ nonsense");
        Assert.NotEmpty(new SettingsStore(path).Current.LlamaDirectory);
        Assert.Equal("{ nonsense", File.ReadAllText(path + ".bak"));
    }

    private static void AssertOption(IReadOnlyList<string> args, string name, string value)
    {
        var index = args.ToList().IndexOf(name);
        Assert.True(index >= 0, name);
        Assert.Equal(value, args[index + 1]);
    }
}
