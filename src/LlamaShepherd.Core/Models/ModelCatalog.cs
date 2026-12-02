using System.Globalization;
using System.Text.RegularExpressions;
using LlamaShepherd.Core.Gguf;

namespace LlamaShepherd.Core.Models;

/// <summary>Finds the GGUF models of the model directories.</summary>
public static partial class ModelCatalog
{
    [GeneratedRegex(@"-(\d{5})-of-(\d{5})$")]
    private static partial Regex ShardSuffix();

    [GeneratedRegex(@"(?:^|[-_.])((?:IQ\d|Q\d|TQ\d|BF16|F16|F32|MXFP4)(?:_[A-Z0-9]+)*)(?=$|[-_.])", RegexOptions.IgnoreCase)]
    private static partial Regex QuantizationName();

    public static Task<IReadOnlyList<ModelEntry>> ScanAsync(IEnumerable<string> directories, bool recursive,
        CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<ModelEntry>>(() => Scan(directories, recursive, cancellationToken), cancellationToken);

    private static List<ModelEntry> Scan(IEnumerable<string> directories, bool recursive, CancellationToken token)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = recursive, IgnoreInaccessible = true };
        var entries = new List<ModelEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var directory in directories.Where(Directory.Exists))
        {
            foreach (var path in Directory.EnumerateFiles(directory, "*.gguf", options))
            {
                token.ThrowIfCancellationRequested();
                if (IsFirstShard(path) && seen.Add(Path.GetFullPath(path)))
                    entries.Add(Load(path));
            }
        }
        return [.. entries.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)];
    }

    // The other shards belong to the entry of the first one. A set without its first shard is listed by whichever
    // file comes first, so that it does not just disappear.
    private static bool IsFirstShard(string path)
    {
        var match = ShardSuffix().Match(Path.GetFileNameWithoutExtension(path));
        if (!match.Success || match.Groups[1].Value == "00001")
            return true;
        var number = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        return !Enumerable.Range(1, number - 1).Any(n => File.Exists(ShardPath(path, match, n)));
    }

    private static string ShardPath(string path, Match match, int number)
    {
        var stem = Path.GetFileNameWithoutExtension(path)[..match.Index];
        return Path.Combine(Path.GetDirectoryName(path) ?? "",
            $"{stem}-{number.ToString("D5", CultureInfo.InvariantCulture)}-of-{match.Groups[2].Value}.gguf");
    }

    public static ModelEntry Load(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var shards = new List<string> { path };
        var missing = false;
        var match = ShardSuffix().Match(name);
        if (match.Success)
        {
            var count = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
            var all = Enumerable.Range(1, count).Select(n => ShardPath(path, match, n)).ToList();
            shards = [.. all.Where(File.Exists)];
            missing = shards.Count < all.Count;
            name = name[..match.Index];
        }

        long size = 0;
        try
        {
            size = shards.Sum(s => new FileInfo(s).Length);
            var files = shards.ConvertAll(GgufReader.Read);
            var header = files[0];
            var tensors = files.SelectMany(f => f.Tensors).ToList();
            var problem = missing ? ModelProblem.MissingShards
                : files.Any(f => f.IsTruncated) ? ModelProblem.Truncated
                : ModelProblem.None;
            return new ModelEntry
            {
                Path = shards[0],
                Name = name,
                Kind = problem == ModelProblem.None ? DetectKind(header, tensors) : ModelKind.Broken,
                Problem = problem,
                SizeBytes = size,
                Architecture = header.Architecture,
                Quantization = DetectQuantization(name),
                ContextLength = (int)(header.GetArchInt("context_length") ?? 0),
                BlockCount = (int)(header.GetArchInt("block_count") ?? 0),
                NextnLayers = (int)(header.GetArchInt("nextn_predict_layers") ?? 0),
                ExpertCount = (int)(header.GetArchInt("expert_count") ?? 0),
                Gguf = header,
                Tensors = tensors,
            };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or OverflowException)
        {
            return new ModelEntry
            {
                Path = shards.FirstOrDefault() ?? path,
                Name = name,
                Kind = ModelKind.Broken,
                Problem = ModelProblem.Unreadable,
                ProblemDetail = ex.Message,
                SizeBytes = size,
                Quantization = DetectQuantization(name),
            };
        }
    }

    private static ModelKind DetectKind(GgufFile header, List<GgufTensor> tensors)
    {
        if (header.Architecture == "clip" || header.GetString("general.type") == "mmproj")
            return ModelKind.Mmproj;
        var hasLayers = tensors.Any(t => t.Layer is not null);
        return hasLayers && !tensors.Any(t => t.Layer == 0) ? ModelKind.DraftHead : ModelKind.Model;
    }

    internal static string DetectQuantization(string name)
    {
        var matches = QuantizationName().Matches(name);
        return matches.Count == 0 ? "" : matches[^1].Groups[1].Value.ToUpperInvariant();
    }

    /// <summary>Projectors and draft heads in the directory of the model that look like they belong to it.</summary>
    public static IEnumerable<ModelEntry> Companions(ModelEntry model, IEnumerable<ModelEntry> all, ModelKind kind) =>
        all.Where(e => e.Kind == kind && (kind == ModelKind.Mmproj || e.Architecture == model.Architecture))
            .OrderByDescending(e => CommonWords(e.Name, model.Name))
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase);

    private static int CommonWords(string a, string b)
    {
        char[] separators = ['-', '_', ' '];
        var words = a.Split(separators).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return b.Split(separators).Distinct(StringComparer.OrdinalIgnoreCase).Count(words.Contains);
    }
}
