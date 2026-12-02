using LlamaShepherd.Core.Gguf;

namespace LlamaShepherd.Core.Models;

public enum ModelKind
{
    /// <summary>A complete model that can be loaded with <c>--model</c>.</summary>
    Model,

    /// <summary>Only the MTP head of a model, for <c>--model-draft</c>.</summary>
    DraftHead,

    /// <summary>Multimodal projector, for <c>--mmproj</c>.</summary>
    Mmproj,

    /// <summary>Damaged or incomplete file.</summary>
    Broken,
}

public enum ModelProblem
{
    None,
    Unreadable,
    Truncated,
    MissingShards,
}

/// <summary>One model of the model directory; a split model is a single entry.</summary>
public sealed class ModelEntry
{
    public required string Path { get; init; }

    public required string Name { get; init; }

    public required ModelKind Kind { get; init; }

    public ModelProblem Problem { get; init; }

    public string? ProblemDetail { get; init; }

    /// <summary>Size of all shards.</summary>
    public required long SizeBytes { get; init; }

    public string Architecture { get; init; } = "";

    /// <summary>Quantization from the file name, e.g. "IQ4_XS".</summary>
    public string Quantization { get; init; } = "";

    public int ContextLength { get; init; }

    /// <summary>All layers, with the MTP ones at the end (<c>block_count</c>).</summary>
    public int BlockCount { get; init; }

    public int NextnLayers { get; init; }

    public int ExpertCount { get; init; }

    /// <summary>The header, for the memory estimate; <c>null</c> when it could not be read.</summary>
    public GgufFile? Gguf { get; init; }

    /// <summary>Tensors of all shards.</summary>
    public IReadOnlyList<GgufTensor> Tensors { get; init; } = [];

    public bool IsMoe => ExpertCount > 1;

    /// <summary>The MTP layer is in the model itself, so <c>draft-mtp</c> works without a draft model.</summary>
    public bool HasEmbeddedMtp => Kind == ModelKind.Model && NextnLayers > 0
        && Tensors.Any(t => t.Name.Contains(".nextn.", StringComparison.Ordinal));
}
