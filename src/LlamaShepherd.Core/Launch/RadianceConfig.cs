using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace LlamaShepherd.Core.Launch;

/// <param name="Cards">HIP indexes of the GPUs; empty runs on the CPU.</param>
/// <param name="GpuHeadroomMiB">Memory left free on each card.</param>
/// <param name="HostHeadroomMiB">System memory left free.</param>
public sealed record RadianceOptions(IReadOnlyList<int> Cards, int GpuHeadroomMiB, int HostHeadroomMiB);

/// <summary>
/// Turns a profile into the YAML file radiance takes all its settings from: radiance has no command line options. The
/// options of llama.cpp that radiance has no equivalent for are left out.
/// </summary>
public static class RadianceConfig
{
    /// <summary>Environment variable that holds the API key, as the file may be read by others.</summary>
    public const string ApiKeyVariable = "RADIANCE_API_KEY";

    /// <summary>The tensor parallel sizes radiance supports, so the numbers of cards that can be selected.</summary>
    public static IReadOnlyList<int> CardCounts { get; } = [1, 2, 3, 4, 8];

    private static readonly JsonSerializerOptions Quoting = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <param name="modelPath">What radiance serves: the GGUF itself or the container converted from it.</param>
    public static string Build(LaunchProfile p, string modelPath, RadianceOptions options)
    {
        var yaml = new StringBuilder();
        yaml.AppendLine("server:");
        yaml.AppendLine($"  host: {Quote(p.Host)}");
        yaml.AppendLine($"  port: {Text(p.Port)}");
        if (!string.IsNullOrEmpty(p.ApiKey))
            yaml.AppendLine($"  api-key-env: {ApiKeyVariable}");
        yaml.AppendLine("memory:");
        yaml.AppendLine($"  gpu-headroom-mib: {Text(options.GpuHeadroomMiB)}");
        yaml.AppendLine($"  host-headroom-mib: {Text(options.HostHeadroomMiB)}");
        if (options.Cards.Count > 0)
            yaml.AppendLine($"cards: [{string.Join(", ", options.Cards.Select(Text))}]");
        yaml.AppendLine("models:");
        yaml.AppendLine($"  {Quote(ModelId(p))}:");
        yaml.AppendLine($"    model: {Quote(modelPath)}");
        yaml.AppendLine($"    tp: {Text(Math.Max(1, options.Cards.Count))}");
        yaml.AppendLine($"    max-model-len: {Text(p.ContextSize)}");
        yaml.AppendLine($"    max-num-seqs: {Text(p.Parallel)}");
        yaml.AppendLine($"    max-num-batched-tokens: {Text(p.BatchSize)}");
        yaml.AppendLine($"    kv-cache-dtype: {KvCacheType(p.CacheTypeK)}");
        yaml.AppendLine($"    temp: {Text(p.Temperature)}");
        yaml.AppendLine($"    top-k: {Text(p.TopK)}");
        yaml.AppendLine($"    top-p: {Text(p.TopP)}");
        if (p.Reasoning == "off")
            yaml.AppendLine("    chat-template-kwargs: {enable_thinking: false}");
        foreach (var line in p.RadianceYaml.Split('\n'))
        {
            if (!string.IsNullOrWhiteSpace(line))
                yaml.AppendLine("    " + line.TrimEnd());
        }
        return yaml.ToString();
    }

    /// <summary>The name of the model in requests: the alias, else the file name.</summary>
    public static string ModelId(LaunchProfile p) =>
        string.IsNullOrWhiteSpace(p.Alias) ? Path.GetFileNameWithoutExtension(p.ModelPath) : p.Alias.Trim();

    /// <summary>The nearest of radiance's KV cache types to a llama.cpp cache type.</summary>
    public static string KvCacheType(string cacheType) => cacheType switch
    {
        "q8_0" => "i8",
        _ when cacheType.StartsWith("q5", StringComparison.Ordinal) => "i6r",
        _ when cacheType.StartsWith("q4", StringComparison.Ordinal) => "i4r",
        _ => "bf16",
    };

    private static string Quote(string value) => JsonSerializer.Serialize(value, Quoting);

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Text(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);
}
