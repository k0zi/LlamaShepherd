using LlamaShepherd.Core.Devices;
using LlamaShepherd.Core.Estimation;
using LlamaShepherd.Core.Gguf;
using LlamaShepherd.Core.Launch;
using LlamaShepherd.Core.Models;
using LlamaShepherd.Core.Settings;

namespace LlamaShepherd.Core.Tests;

public sealed class EstimationTests
{
    private const long MiB = 1024 * 1024;

    /// <summary>
    /// 100 layers of 100 MiB + 100 MiB output; per layer 1 MiB KV per 1024 tokens (f16); 200 MiB compute per device.
    /// </summary>
    private sealed class FakeMeasurer : IFitMeasurer
    {
        public int Calls { get; private set; }

        public string? Error { get; init; }

        public Task<FitReport> MeasureAsync(LaunchProfile p, CancellationToken cancellationToken)
        {
            Calls++;
            if (Error is not null)
                throw new FitParamsException(Error);
            var offloaded = p.Devices.Count == 0 ? 0 : Math.Min(p.GpuLayers ?? 101, 101);
            var kvScale = (GgmlTypes.BytesPerElement(p.CacheTypeK) + GgmlTypes.BytesPerElement(p.CacheTypeV)) / 4;
            var kvPerLayer = p.ContextSize / 1024.0 * kvScale;
            var split = p.TensorSplit.Count == p.Devices.Count && p.Devices.Count > 0
                ? p.TensorSplit
                : [.. Enumerable.Repeat(1.0, p.Devices.Count)];
            var rows = new List<FitRow>();
            for (var i = 0; i < p.Devices.Count; i++)
            {
                var layers = offloaded * split[i] / split.Sum();
                rows.Add(new FitRow(p.Devices[i], layers * 100, layers * kvPerLayer, 200));
            }
            rows.Add(new FitRow("Host", (101 - offloaded) * 100, (101 - offloaded) * kvPerLayer, 50));
            return Task.FromResult(new FitReport(rows));
        }
    }

    private static ModelEntry Model(int context = 262144, int nextn = 0) => new()
    {
        Path = "/m.gguf",
        Name = "m",
        Kind = ModelKind.Model,
        SizeBytes = 10100 * MiB,
        Architecture = "llama",
        BlockCount = 100,
        ContextLength = context,
        NextnLayers = nextn,
        Tensors =
        [
            .. Enumerable.Range(0, 100).Select(i => new GgufTensor($"blk.{i}.w", 0, 0, 100 * MiB)),
            new GgufTensor("output.weight", 0, 0, 100 * MiB),
        ],
    };

    private static EstimateRequest Request(LaunchProfile profile, ModelEntry? model = null, int gpuFree = 16000,
        int available = 80000, IReadOnlyDictionary<string, double>? pending = null, int secondFree = 0) =>
        new(profile, model ?? Model(), null, null,
            new HardwareSnapshot(
            [
                new GpuDevice("V0", "Card", 16304, gpuFree),
                new GpuDevice("V1", "Card", 16304, secondFree == 0 ? gpuFree : secondFree),
                new GpuDevice("V2", "iGPU", 102912, 78000, IsIntegrated: true),
            ], new SystemMemory(125000, available)),
            new AppSettings(), pending ?? new Dictionary<string, double>());

    private static LaunchProfile Profile(params string[] devices) => new()
    {
        ModelPath = "/m.gguf",
        Devices = devices,
        CacheTypeK = "f16",
        CacheTypeV = "f16",
        ContextSize = 8192,
        CacheRamMiB = 0,
    };

    private static Task<MemoryEstimate> EstimateAsync(EstimateRequest request, IFitMeasurer? measurer = null) =>
        new MemoryEstimator(measurer ?? new FakeMeasurer()).EstimateAsync(request, CancellationToken.None);

    [Fact]
    public async Task Fits_and_finds_the_largest_context()
    {
        var estimate = await EstimateAsync(Request(Profile("V0")));

        Assert.Equal(Verdict.Fits, estimate.Verdict);
        // Budget 16000 - 512; 10100 weights, 200 compute, 3 rounding; 101 MiB per 1024 tokens.
        var expected = (int)((15488 - 10303) / (101 / 1024.0)) / 256 * 256;
        Assert.Equal(expected, estimate.MaxContext);
        Assert.False(estimate.IsMaxContextOfModel);
        Assert.InRange(estimate.MaxContextByCacheType["q8_0"], expected * 1.8, expected * 1.95);
        Assert.Equal(expected, estimate.MaxContextByCacheType["f16"]);
    }

    [Fact]
    public async Task Context_is_limited_by_the_model()
    {
        var estimate = await EstimateAsync(Request(Profile("V0"), Model(context: 32768)));
        Assert.Equal(32768, estimate.MaxContext);
        Assert.True(estimate.IsMaxContextOfModel);
    }

    [Fact]
    public async Task Reports_a_context_that_is_too_large()
    {
        var estimate = await EstimateAsync(Request(Profile("V0") with { ContextSize = 131072 }));
        Assert.Equal(Verdict.ContextTooLarge, estimate.Verdict);
        Assert.True(estimate.MaxContext > 40000);
    }

    [Fact]
    public async Task Using_the_reserve_is_tight()
    {
        // Needs 10303 + 808 for the context.
        var estimate = await EstimateAsync(Request(Profile("V0"), gpuFree: 11300));
        Assert.Equal(Verdict.Tight, estimate.Verdict);
    }

    [Fact]
    public async Task Suggests_moving_layers_to_the_cpu()
    {
        var estimate = await EstimateAsync(Request(Profile("V0"), gpuFree: 6000));
        Assert.Equal(Verdict.NeedsCpu, estimate.Verdict);
        // (6000 - 512 - 203) / 108
        Assert.Equal(48, estimate.Suggestion!.GpuLayers);
    }

    [Fact]
    public async Task Quick_estimate_tells_what_would_run_with_the_cpu()
    {
        var withCpu = await EstimateAsync(Request(Profile("V0"), gpuFree: 6000) with { Quick = true });
        Assert.Equal(Verdict.NeedsCpu, withCpu.Verdict);
        var never = await EstimateAsync(Request(Profile("V0"), gpuFree: 6000, available: 6000) with { Quick = true });
        Assert.Equal(Verdict.DoesNotFit, never.Verdict);
    }

    [Fact]
    public async Task Does_not_fit_without_system_memory_either()
    {
        var estimate = await EstimateAsync(Request(Profile("V0"), gpuFree: 6000, available: 6000));
        Assert.Equal(Verdict.DoesNotFit, estimate.Verdict);
    }

    [Fact]
    public async Task Loading_instances_reduce_the_free_memory()
    {
        var estimate = await EstimateAsync(Request(Profile("V0"),
            pending: new Dictionary<string, double> { ["V0"] = 8000 }));
        Assert.Equal(8000, estimate.Devices[0].Free);
        Assert.Equal(Verdict.NeedsCpu, estimate.Verdict);
    }

    [Fact]
    public async Task Integrated_gpu_and_system_share_a_pool()
    {
        var fits = await EstimateAsync(Request(Profile("V2"), available: 20000));
        Assert.Equal(20000 - 4096, fits.Devices[0].Budget);
        Assert.Equal(Verdict.Fits, fits.Verdict);

        var full = await EstimateAsync(Request(Profile("V2") with { CacheRamMiB = 8192 }, available: 20000));
        Assert.NotEqual(Verdict.Fits, full.Verdict);
    }

    [Fact]
    public async Task Split_follows_the_free_memory()
    {
        var estimate = await EstimateAsync(Request(Profile("V0", "V1"), gpuFree: 12000, secondFree: 6000));
        Assert.Equal(Verdict.Fits, estimate.Verdict);
        Assert.Equal(101, estimate.Profile.TensorSplit.Sum());
        Assert.InRange(estimate.Profile.TensorSplit[0], 62, 82);
    }

    [Fact]
    public async Task Integrated_gpu_gets_only_the_rest()
    {
        var estimate = await EstimateAsync(Request(Profile("V0", "V2"), gpuFree: 8000));
        Assert.Equal(Verdict.Fits, estimate.Verdict);
        Assert.InRange(estimate.Profile.TensorSplit[0], 55, 70);
    }

    [Fact]
    public async Task Largest_context_uses_the_integrated_gpu()
    {
        var estimate = await EstimateAsync(Request(Profile("V0", "V2"), gpuFree: 8000));
        Assert.Equal(262144, estimate.MaxContext);
        var quick = await EstimateAsync(Request(Profile("V0", "V2"), gpuFree: 8000) with { Quick = true });
        Assert.InRange(quick.MaxContext, 8192, 262143);
    }

    [Fact]
    public async Task A_given_split_is_kept()
    {
        var estimate = await EstimateAsync(Request(Profile("V0", "V1") with { TensorSplit = [3, 1] }));
        Assert.Equal([3, 1], estimate.Profile.TensorSplit);
    }

    [Fact]
    public async Task Errors_are_never_a_fit()
    {
        var broken = await EstimateAsync(Request(Profile("V0")),
            new FakeMeasurer { Error = "unknown model architecture: 'x'" });
        Assert.Equal(Verdict.NotRunnable, broken.Verdict);
        Assert.Contains("unknown model architecture", broken.Message);

        var unknown = await EstimateAsync(Request(Profile("V0")), new FakeMeasurer { Error = "/x/llama-fit-params not found" });
        Assert.Equal(Verdict.Unknown, unknown.Verdict);
    }

    [Fact]
    public async Task Parallel_slots_multiply_the_context_of_the_model()
    {
        var estimate = await EstimateAsync(Request(Profile("V0") with { Parallel = 2 }, Model(context: 16384)));
        Assert.Equal(32768, estimate.MaxContext);
    }

    [Theory]
    [InlineData(new[] { 1.0, 1.0 }, new[] { 5, 5 })]
    [InlineData(new[] { 3.0, 1.0 }, new[] { 8, 2 })]
    [InlineData(new[] { 0.0, 1.0 }, new[] { 0, 10 })]
    [InlineData(new[] { 0.0, 0.0 }, new[] { 5, 5 })]
    public void Initial_split(double[] budgets, int[] expected)
    {
        var counts = SplitPlanner.InitialCounts([.. Enumerable.Repeat(1.0, 10)], budgets);
        Assert.Equal(expected, counts);
    }

    [Fact]
    public void Cpu_experts_are_not_part_of_the_layer_size()
    {
        var model = new ModelEntry
        {
            Path = "", Name = "", Kind = ModelKind.Model, SizeBytes = 0, BlockCount = 2, ExpertCount = 8,
            Tensors =
            [
                new GgufTensor("blk.0.ffn_up_exps.weight", 0, 0, 10 * MiB), new GgufTensor("blk.0.a", 0, 0, MiB),
                new GgufTensor("blk.1.ffn_up_exps.weight", 0, 0, 10 * MiB), new GgufTensor("blk.1.a", 0, 0, MiB),
                new GgufTensor("token_embd.weight", 0, 0, 5 * MiB), new GgufTensor("output.weight", 0, 0, 7 * MiB),
            ],
        };
        Assert.Equal([1, 11, 7], SplitPlanner.UnitSizes(new LaunchProfile { CpuMoeLayers = 1 }, model));
        Assert.Equal([11, 7], SplitPlanner.UnitSizes(new LaunchProfile { CpuMoeLayers = 1, GpuLayers = 2 }, model));
    }

    [Fact]
    public void Mtp_memory_of_the_27B()
    {
        using var dir = new TempDirectory();
        var gguf = TestGguf.Model(blocks: 65, nextn: 1)
            .With("qwen35.attention.head_count_kv", 4u).With("qwen35.attention.key_length", 256u)
            .With("qwen35.attention.value_length", 256u).With("qwen35.full_attention_interval", 4u)
            .With("qwen35.ssm.inner_size", 6144u).With("qwen35.ssm.state_size", 128u)
            .With("qwen35.ssm.conv_kernel", 4u).With("qwen35.ssm.group_count", 16u)
            .Layers(0, 64, 8).Tensor("blk.64.nextn.eh_proj.weight", MiB / 4).Write(dir.Path, "m.gguf");
        var model = ModelCatalog.Load(gguf);
        var profile = new LaunchProfile
        {
            Devices = ["V0", "V1"],
            SpecType = SpeculativeType.DraftMtp,
            DraftCacheTypeK = "q8_0",
            DraftCacheTypeV = "q8_0",
            SpecNMax = 2,
        };

        var extra = ExtraMemory.Compute(profile, model, null, null, [0.5, 0.5]);

        // Half of the 2 * 149.6 MiB of recurrent rows on each; the MTP layer and its KV cache on the last device.
        Assert.Equal(149.6, extra["V0"].Fixed, 0.1);
        Assert.Equal(149.6 + 1, extra["V1"].Fixed, 0.1);
        Assert.Equal(272, extra["V1"].PerToken * 131072, 0.5);
        Assert.Equal("V1", extra.RepeatedComputeDevice);
        Assert.False(extra.IsIncomplete);
    }

    [Fact]
    public void Parses_fit_params()
    {
        var report = FitParamsRunner.Parse(new ToolResult(0, "Vulkan0 5752 1741 321 \nHost 520 0 245 \n", "WARNING: radv"));
        Assert.Equal(new FitRow("Vulkan0", 5752, 1741, 321), report["Vulkan0"]);
        Assert.Equal(520, report.Host.Model);

        var error = Assert.Throws<FitParamsException>(() => FitParamsRunner.Parse(new ToolResult(134, "",
            "0.00.144.572 E llama_model_load: error loading model: unknown model architecture: 'diffusion-gemma'\n"
            + "terminate called")));
        Assert.Equal("unknown model architecture: 'diffusion-gemma'", error.Message);

        error = Assert.Throws<FitParamsException>(() =>
            FitParamsRunner.Parse(new ToolResult(1, "", "error: invalid argument: --no-mmap")));
        Assert.Equal("invalid argument: --no-mmap", error.Message);
    }
}
