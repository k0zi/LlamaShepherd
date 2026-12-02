using LlamaShepherd.Core.Devices;
using LlamaShepherd.Core.Estimation;
using LlamaShepherd.Core.Launch;
using LlamaShepherd.Core.Models;
using LlamaShepherd.Core.Settings;

namespace LlamaShepherd.Core.Tests;

/// <summary>
/// Against the installed llama.cpp and the models of this computer. Nothing is loaded; without them the tests pass
/// without checking anything.
/// </summary>
public sealed class LlamaIntegrationTests
{
    private static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static readonly string Models = Path.Combine(Home, "Develop/ai-models/coders");
    private static readonly LlamaInstallation Llama = 
        LlamaInstallation.Locate(Path.Combine(Home, "Develop/GitHub/llama.cpp"));

    private readonly ToolRunner _tools = new();

    [Fact]
    public async Task Measures_the_reference_model()
    {
        var path = Path.Combine(Models, "Qwen3.8-27B-UD-IQ4_XS.gguf");
        if (!File.Exists(path) || !Llama.HasFitParams)
            return;
        var report = await new FitParamsRunner(_tools, () => Llama).MeasureAsync(new LaunchProfile
        {
            ModelPath = path,
            Devices = ["Vulkan0"],
            ContextSize = 131072,
        }, CancellationToken.None);
        // Build 9765 gave 12726, 4505 and 326 MiB; the compute buffer is different in every build.
        var row = report["Vulkan0"];
        Assert.InRange(row.Model, 12400, 13100);
        Assert.InRange(row.Context, 4300, 4700);
        Assert.InRange(row.Compute, 1, 2000);
    }

    [Theory]
    [InlineData("diffusiongemma-26B-A4B-it-Q6_K.gguf", Verdict.NotRunnable)]
    [InlineData("edwixx__diffusiongemma-26B-A4B-it-HERETIC-Uncensored-Q5_K_M.gguf", Verdict.NotRunnable)]
    [InlineData("mtp-Qwen3.8-27B-Q4_0.gguf", Verdict.NotRunnable)]
    [InlineData("Qwen3.8-27B-UD-IQ4_XS.gguf", Verdict.Fits)]
    public async Task Judges_the_models(string name, Verdict expected)
    {
        var path = Path.Combine(Models, name);
        if (!File.Exists(path) || !Llama.HasFitParams)
            return;
        var hardware = await new DeviceService(_tools).QueryAsync(Llama, CancellationToken.None);
        var cards = hardware.Devices.Where(d => !d.IsIntegrated).ToList();
        if (cards.Count < 2)
            return;
        // Empty cards, whatever runs on them now.
        hardware = hardware with { Devices = [.. cards.Select(d => d with { FreeMiB = d.TotalMiB })] };
        var profile = new LaunchProfile { ModelPath = path, Devices = [.. cards.Select(d => d.Id)], ContextSize = 65536 };
        var estimator = new MemoryEstimator(new FitParamsRunner(_tools, () => Llama));

        var estimate = await estimator.EstimateAsync(new EstimateRequest(profile, ModelCatalog.Load(path), null, null,
            hardware, new AppSettings(), new Dictionary<string, double>()), CancellationToken.None);

        Assert.Equal(expected, estimate.Verdict);
        if (expected == Verdict.Fits)
            Assert.True(estimate.MaxContext >= 131072, estimate.MaxContext.ToString());
    }
}
