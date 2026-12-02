using LlamaShepherd.Core.Gguf;
using LlamaShepherd.Core.Launch;
using LlamaShepherd.Core.Models;

namespace LlamaShepherd.Core.Estimation;

/// <summary>Memory in MiB: a fixed part and one that grows with the context.</summary>
public readonly record struct LinearMemory(double Fixed, double PerToken)
{
    public double At(double tokens) => Fixed + PerToken * tokens;

    public static LinearMemory operator +(LinearMemory a, LinearMemory b) =>
        new(a.Fixed + b.Fixed, a.PerToken + b.PerToken);
}

/// <summary>
/// What llama-fit-params does not measure, as it knows neither the projector nor speculative decoding: computed here
/// from the model files. The compute buffers of these are rough, deliberately high values.
/// </summary>
public sealed class ExtraMemory
{
    private const double MiB = 1024 * 1024;

    private readonly Dictionary<string, LinearMemory> _byDevice = new(StringComparer.Ordinal);

    /// <summary>
    /// Device whose measured compute buffer is needed a second time, for the MTP context. Its host buffer is too.
    /// </summary>
    public string? RepeatedComputeDevice { get; private set; }

    /// <summary>Something is used whose memory cannot be computed.</summary>
    public bool IsIncomplete { get; private set; }

    public bool IsEmpty => _byDevice.Count == 0;

    public LinearMemory this[string device] => _byDevice.GetValueOrDefault(device);

    /// <param name="layerShare">Share of the layers on each device, in the order of the profile's devices.</param>
    public static ExtraMemory Compute(LaunchProfile profile, ModelEntry model, ModelEntry? draft, ModelEntry? mmproj,
        IReadOnlyList<double> layerShare)
    {
        var extra = new ExtraMemory();
        if (mmproj is not null)
            extra.AddProjector(profile, mmproj);
        if (profile.SpecType == SpeculativeType.DraftMtp)
            extra.AddMtp(profile, model, draft, layerShare);
        return extra;
    }

    private void AddProjector(LaunchProfile profile, ModelEntry mmproj)
    {
        var weights = mmproj.Tensors.Sum(t => t.Bytes) / MiB;
        var device = profile.MmprojOffload && profile.Devices.Count > 0 ? profile.Devices[0] : FitReport.HostName;
        Add(device, new LinearMemory(weights + Math.Max(512, weights / 2), 0));
    }

    private void AddMtp(LaunchProfile profile, ModelEntry model, ModelEntry? draft, IReadOnlyList<double> layerShare)
    {
        var source = draft ?? model;
        if (source.Gguf is not { } gguf || source.NextnLayers == 0 || !source.Architecture.StartsWith("qwen35", StringComparison.Ordinal))
        {
            IsIncomplete = true;
            return;
        }

        // The MTP layer is the last one, so it is on the last device that gets layers.
        var device = FitReport.HostName;
        for (var i = 0; i < profile.Devices.Count; i++)
        {
            if (layerShare[i] > 0)
                device = profile.Devices[i];
        }

        // llama-fit-params skips the tensors of the MTP layer ("unused tensor").
        var weights = draft is null ? MtpLayerBytes(model) : DraftHeadBytes(draft);
        var kvElements = source.NextnLayers * (gguf.GetArchInt("attention.head_count_kv") ?? 0);
        var kvPerToken = kvElements
            * ((gguf.GetArchInt("attention.key_length") ?? 0) * GgmlTypes.BytesPerElement(profile.DraftCacheTypeK)
                + (gguf.GetArchInt("attention.value_length") ?? 0) * GgmlTypes.BytesPerElement(profile.DraftCacheTypeV));
        Add(device, new LinearMemory(weights / MiB, 0));
        Add(profile.KvOffload ? device : FitReport.HostName, new LinearMemory(0, kvPerToken / MiB));
        RepeatedComputeDevice = device;

        AddRecurrentRows(profile, model, layerShare);
    }

    // The target context keeps a copy of its recurrent state for each drafted token, to roll back.
    private void AddRecurrentRows(LaunchProfile profile, ModelEntry model, IReadOnlyList<double> layerShare)
    {
        if (model.Gguf is not { } gguf)
            return;
        var interval = gguf.GetArchInt("full_attention_interval") ?? 0;
        var inner = gguf.GetArchInt("ssm.inner_size") ?? 0;
        if (interval <= 1 || inner == 0)
            return;
        var state = gguf.GetArchInt("ssm.state_size") ?? 0;
        var conv = gguf.GetArchInt("ssm.conv_kernel") ?? 0;
        var groups = gguf.GetArchInt("ssm.group_count") ?? 0;
        var layers = model.BlockCount - model.NextnLayers;
        var recurrentLayers = layers - layers / interval;
        var perRow = 4.0 * ((conv - 1) * (inner + 2 * groups * state) + state * inner) * recurrentLayers / MiB;
        var total = perRow * profile.SpecNMax * profile.Parallel;

        if (profile.Devices.Count == 0 || !profile.KvOffload)
        {
            Add(FitReport.HostName, new LinearMemory(total, 0));
            return;
        }
        for (var i = 0; i < profile.Devices.Count; i++)
            Add(profile.Devices[i], new LinearMemory(total * layerShare[i], 0));
    }

    private static long MtpLayerBytes(ModelEntry model) =>
        model.Tensors.Where(t => t.Layer >= model.BlockCount - model.NextnLayers).Sum(t => t.Bytes);

    // The token embeddings stay in the system memory, unless they are also the output layer.
    private static long DraftHeadBytes(ModelEntry draft)
    {
        var hasOutput = draft.Tensors.Any(t => t.Name == "output.weight");
        return draft.Tensors
            .Where(t => !hasOutput || !t.Name.StartsWith("token_embd.", StringComparison.Ordinal))
            .Sum(t => t.Bytes);
    }

    private void Add(string device, LinearMemory memory)
    {
        if (memory != default)
            _byDevice[device] = this[device] + memory;
    }
}
