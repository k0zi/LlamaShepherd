namespace LlamaShepherd.Core.Gguf;

public sealed record GgufTensor(string Name, uint Type, long Offset, long Bytes)
{
    /// <summary>Layer of a <c>blk.N.*</c> tensor, else <c>null</c>.</summary>
    public int? Layer { get; } = ParseLayer(Name);

    public bool IsExpert => Name.Contains("_exps.", StringComparison.Ordinal);

    private static int? ParseLayer(string name)
    {
        if (!name.StartsWith("blk.", StringComparison.Ordinal))
            return null;
        var end = name.IndexOf('.', 4);
        return end > 4 && int.TryParse(name.AsSpan(4, end - 4), out var layer) ? layer : null;
    }
}

/// <summary>Header of one GGUF file: metadata and tensor list, without the tensor data.</summary>
public sealed class GgufFile
{
    internal GgufFile(IReadOnlyDictionary<string, object> metadata, IReadOnlyList<GgufTensor> tensors, long dataOffset,
        long fileSize)
    {
        Metadata = metadata;
        Tensors = tensors;
        DataOffset = dataOffset;
        FileSize = fileSize;
    }

    /// <summary>Scalars (long, double, bool, string) and short numeric arrays (long[]).</summary>
    public IReadOnlyDictionary<string, object> Metadata { get; }

    public IReadOnlyList<GgufTensor> Tensors { get; }

    public long DataOffset { get; }

    public long FileSize { get; }

    /// <summary>Some tensor data is missing: an interrupted download.</summary>
    public bool IsTruncated => Tensors.Any(t => DataOffset + t.Offset + t.Bytes > FileSize);

    public string Architecture => GetString("general.architecture") ?? "";

    public string? GetString(string key) => Metadata.GetValueOrDefault(key) as string;

    public long? GetInt(string key) => Metadata.GetValueOrDefault(key) switch
    {
        long value => value,
        double value => (long)value,
        long[] { Length: > 0 } values => values.Max(), // per layer values: the largest is the safe one
        _ => null,
    };

    /// <summary>An <c>{architecture}.{key}</c> value.</summary>
    public long? GetArchInt(string key) => GetInt($"{Architecture}.{key}");

    public long[]? GetArchArray(string key) => Metadata.GetValueOrDefault($"{Architecture}.{key}") as long[];
}
