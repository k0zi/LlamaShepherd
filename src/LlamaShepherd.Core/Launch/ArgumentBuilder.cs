using System.Globalization;

namespace LlamaShepherd.Core.Launch;

/// <summary>
/// The one place that turns a profile into command line options, for the server and for the memory estimate, so that
/// both describe the same configuration.
/// </summary>
public static class ArgumentBuilder
{
    /// <summary>Options that decide the memory use; llama-server and llama-fit-params both know them.</summary>
    private static List<string> MemoryArguments(LaunchProfile p)
    {
        var args = new List<string>
        {
            "--model", p.ModelPath,
            "--ctx-size", Text(p.ContextSize),
            "--cache-type-k", p.CacheTypeK,
            "--cache-type-v", p.CacheTypeV,
            "--flash-attn", EffectiveFlashAttention(p),
            "--batch-size", Text(p.BatchSize),
            "--ubatch-size", Text(Math.Min(p.UBatchSize, p.BatchSize)),
            "--parallel", Text(p.Parallel),
            "--fit", "off",
        };
        if (p.Devices.Count == 0)
        {
            args.AddRange(["--device", "none", "--n-gpu-layers", "0"]);
        }
        else
        {
            args.AddRange(["--device", string.Join(',', p.Devices)]);
            args.AddRange(["--n-gpu-layers", p.GpuLayers is { } layers ? Text(layers) : "all"]);
            if (p.Devices.Count > 1)
            {
                args.AddRange(["--split-mode", p.SplitMode]);
                if (p.TensorSplit.Count == p.Devices.Count)
                    args.AddRange(["--tensor-split", string.Join(',', p.TensorSplit.Select(Text))]);
            }
        }
        if (p.CpuMoeLayers > 0)
            args.AddRange(["--n-cpu-moe", Text(p.CpuMoeLayers)]);
        if (!p.KvOffload)
            args.Add("--no-kv-offload");
        return args;
    }

    /// <summary><c>llama-fit-params</c>: prints the memory needed, allocates nothing.</summary>
    public static IReadOnlyList<string> FitParams(LaunchProfile profile) =>
        [.. MemoryArguments(profile), "--fit-print", "on"];

    public static IReadOnlyList<string> Server(LaunchProfile p)
    {
        var args = MemoryArguments(p);
        args.Add(p.KvUnified ? "--kv-unified" : "--no-kv-unified");
        args.AddRange(["--load-mode", p.LoadMode]);
        args.AddRange(["--threads", Text(p.Threads), "--threads-batch", Text(p.Threads)]);

        // Without these the projector and the draft model go to the first GPU instead of the selected ones.
        var devices = p.Devices.Count == 0 ? "none" : string.Join(',', p.Devices);
        if (!string.IsNullOrEmpty(p.MmprojPath))
        {
            args.AddRange(["--mmproj", p.MmprojPath]);
            args.AddRange(p.MmprojOffload && p.Devices.Count > 0
                ? ["--mmproj-device", p.Devices[0]]
                : ["--no-mmproj-offload"]);
        }
        if (p.SpecType != SpeculativeType.None)
        {
            args.AddRange(["--spec-type", p.SpecType, "--spec-draft-n-max", Text(p.SpecNMax)]);
            args.AddRange(["--spec-draft-type-k", p.DraftCacheTypeK, "--spec-draft-type-v", p.DraftCacheTypeV]);
            if (p.UsesDraftModel)
                args.AddRange(["--spec-draft-model", p.DraftModelPath!, "--spec-draft-device", devices]);
        }

        args.AddRange(["--temperature", Text(p.Temperature), "--top-k", Text(p.TopK), "--top-p", Text(p.TopP)]);
        args.AddRange(["--repeat-penalty", Text(p.RepeatPenalty), "--presence-penalty", Text(p.PresencePenalty)]);

        args.AddRange(["--reasoning", p.Reasoning]);
        if (p.ReasoningEffort != "default")
            args.AddRange(["--reasoning-effort", p.ReasoningEffort]);
        args.Add(p.ReasoningPreserve ? "--reasoning-preserve" : "--no-reasoning-preserve");

        args.AddRange(["--host", p.Host, "--port", Text(p.Port)]);
        if (!string.IsNullOrWhiteSpace(p.Alias))
            args.AddRange(["--alias", p.Alias.Trim()]);
        if (p.Metrics)
            args.Add("--metrics");
        args.AddRange(["--cache-reuse", Text(p.CacheReuse), "--cache-ram", Text(p.CacheRamMiB)]);
        args.AddRange(["--checkpoint-min-step", Text(p.CheckpointMinStep), "--log-colors", "off"]);
        args.AddRange(CommandLine.Split(p.ExtraArguments));
        return args;
    }

    /// <summary>llama.cpp refuses a quantized V cache without flash attention.</summary>
    public static string EffectiveFlashAttention(LaunchProfile p) =>
        p.FlashAttention == "off" && Gguf.GgmlTypes.IsQuantized(p.CacheTypeV) ? "on" : p.FlashAttention;

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Text(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);
}
