namespace LlamaShepherd.Core.Gguf;

/// <summary>Block layout of the tensor types (<c>ggml_type</c>) and of the KV cache types llama.cpp accepts.</summary>
public static class GgmlTypes
{
    private static readonly Dictionary<uint, (int BlockSize, int BlockBytes)> Layouts = new()
    {
        [0] = (1, 4), // F32
        [1] = (1, 2), // F16
        [2] = (32, 18), // Q4_0
        [3] = (32, 20), // Q4_1
        [6] = (32, 22), // Q5_0
        [7] = (32, 24), // Q5_1
        [8] = (32, 34), // Q8_0
        [9] = (32, 36), // Q8_1
        [10] = (256, 84), // Q2_K
        [11] = (256, 110), // Q3_K
        [12] = (256, 144), // Q4_K
        [13] = (256, 176), // Q5_K
        [14] = (256, 210), // Q6_K
        [15] = (256, 292), // Q8_K
        [16] = (256, 66), // IQ2_XXS
        [17] = (256, 74), // IQ2_XS
        [18] = (256, 98), // IQ3_XXS
        [19] = (256, 32), // IQ1_S
        [20] = (32, 18), // IQ4_NL
        [21] = (256, 110), // IQ3_S
        [22] = (256, 82), // IQ2_S
        [23] = (256, 136), // IQ4_XS
        [24] = (1, 1), // I8
        [25] = (1, 2), // I16
        [26] = (1, 4), // I32
        [27] = (1, 8), // I64
        [28] = (1, 8), // F64
        [29] = (256, 56), // IQ1_M
        [30] = (1, 2), // BF16
        [34] = (256, 54), // TQ1_0
        [35] = (256, 66), // TQ2_0
        [39] = (32, 17), // MXFP4
    };

    /// <summary>Cache types of <c>--cache-type-k/v</c> with their size per element.</summary>
    private static readonly Dictionary<string, double> CacheTypeBytes = new(StringComparer.Ordinal)
    {
        ["f32"] = 4,
        ["f16"] = 2,
        ["bf16"] = 2,
        ["q8_0"] = 34 / 32.0,
        ["q5_1"] = 24 / 32.0,
        ["q5_0"] = 22 / 32.0,
        ["q4_1"] = 20 / 32.0,
        ["q4_0"] = 18 / 32.0,
    };

    public static IReadOnlyList<string> CacheTypes { get; } = [.. CacheTypeBytes.Keys];

    /// <summary>Bytes per element of a cache type; an unknown type counts as f16, the largest common one.</summary>
    public static double BytesPerElement(string cacheType) => CacheTypeBytes.GetValueOrDefault(cacheType, 2);

    /// <summary>Only float types work without flash attention as the V cache.</summary>
    public static bool IsQuantized(string cacheType) => cacheType.StartsWith('q');

    /// <summary>Size of a tensor, or <c>null</c> for a type this table does not know.</summary>
    public static long? TensorBytes(uint type, long elements) =>
        Layouts.TryGetValue(type, out var layout)
            ? (elements + layout.BlockSize - 1) / layout.BlockSize * layout.BlockBytes
            : null;
}
