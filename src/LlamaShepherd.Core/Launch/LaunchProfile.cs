namespace LlamaShepherd.Core.Launch;

public static class SpeculativeType
{
    public const string None = "none";
    public const string DraftMtp = "draft-mtp";
    public const string DraftSimple = "draft-simple";

    public static IReadOnlyList<string> All { get; } = [None, DraftMtp, DraftSimple];
}

/// <summary>Everything that is needed to start one server. The defaults are those of the run_*.sh scripts.</summary>
public sealed record LaunchProfile
{
    public string ModelPath { get; init; } = "";

    /// <summary>One of <see cref="Launch.Engine"/>.</summary>
    public string Engine { get; init; } = Launch.Engine.LlamaCpp;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsRadiance => Engine == Launch.Engine.Radiance;

    // Context and KV cache
    public int ContextSize { get; init; } = 32768;
    public string CacheTypeK { get; init; } = "q8_0";
    public string CacheTypeV { get; init; } = "q8_0";
    public string FlashAttention { get; init; } = "on";
    public bool KvOffload { get; init; } = true;
    public int BatchSize { get; init; } = 1024;
    public int UBatchSize { get; init; } = 256;
    public int Parallel { get; init; } = 1;
    public bool KvUnified { get; init; }

    // Devices. An empty list runs on the CPU.
    public IReadOnlyList<string> Devices { get; init; } = [];
    public string SplitMode { get; init; } = "layer";

    /// <summary>Proportions in the order of <see cref="Devices"/>; empty lets the planner choose.</summary>
    public IReadOnlyList<double> TensorSplit { get; init; } = [];

    /// <summary>Layers on the GPUs; <c>null</c> is all of them.</summary>
    public int? GpuLayers { get; init; }

    /// <summary>Layers whose MoE experts stay in the system memory.</summary>
    public int CpuMoeLayers { get; init; }

    public string LoadMode { get; init; } = "auto";
    public int Threads { get; init; } = 12;

    // Multimodal projector
    public string? MmprojPath { get; init; }
    public bool MmprojOffload { get; init; } = true;

    // Speculative decoding
    public string SpecType { get; init; } = SpeculativeType.None;
    public string? DraftModelPath { get; init; }
    public int SpecNMax { get; init; } = 2;
    public string DraftCacheTypeK { get; init; } = "q4_0";
    public string DraftCacheTypeV { get; init; } = "q4_0";

    // Sampling
    public double Temperature { get; init; } = 1.0;
    public int TopK { get; init; } = 20;
    public double TopP { get; init; } = 0.95;
    public double RepeatPenalty { get; init; } = 1.0;
    public double PresencePenalty { get; init; }

    // Reasoning
    public string Reasoning { get; init; } = "on";
    public string ReasoningEffort { get; init; } = "default";
    public bool ReasoningPreserve { get; init; } = true;

    // Server
    public string Host { get; init; } = "127.0.0.1";
    public int Port { get; init; } = 8080;
    public string Alias { get; init; } = "";
    public string ApiKey { get; init; } = "";
    public bool Metrics { get; init; } = true;
    public int CacheReuse { get; init; } = 256;
    public int CacheRamMiB { get; init; } = 8192;
    public int CheckpointMinStep { get; init; } = 1024;

    /// <summary>More options of llama-server, as on a command line.</summary>
    public string ExtraArguments { get; init; } = "";

    /// <summary>More keys of the model for radiance, as YAML lines.</summary>
    public string RadianceYaml { get; init; } = "";

    public bool UsesDraftModel => SpecType != SpeculativeType.None && !string.IsNullOrEmpty(DraftModelPath);
}
