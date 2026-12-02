using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using LlamaShepherd.Core.Launch;

namespace LlamaShepherd.Core.Estimation;

/// <summary>Memory in MiB that llama.cpp needs on one device (or "Host").</summary>
public sealed record FitRow(string Device, double Model, double Context, double Compute)
{
    public double Total => Model + Context + Compute;
}

public sealed record FitReport(IReadOnlyList<FitRow> Rows)
{
    public const string HostName = "Host";

    public FitRow this[string device] => Rows.FirstOrDefault(r => r.Device == device) ?? new FitRow(device, 0, 0, 0);

    public FitRow Host => this[HostName];
}

/// <summary>llama.cpp cannot load the model (or the options); the message is its own.</summary>
public sealed class FitParamsException(string message) : Exception(message);

public interface IFitMeasurer
{
    /// <exception cref="FitParamsException" />
    Task<FitReport> MeasureAsync(LaunchProfile profile, CancellationToken cancellationToken);
}

/// <summary>
/// Measures with <c>llama-fit-params --fit-print on</c>: llama.cpp builds the model and the context without allocating
/// them, so the numbers are those of the real run.
/// </summary>
public sealed partial class FitParamsRunner(IToolRunner tools, Func<LlamaInstallation> installation) : IFitMeasurer
{
    private const int MaxCached = 2000;

    private readonly ConcurrentDictionary<string, FitReport> _cache = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _slots = new(2);

    [GeneratedRegex(@"^(\S+) (\d+) (\d+) (\d+)\s*$", RegexOptions.Multiline)]
    private static partial Regex Row();

    [GeneratedRegex(@"error loading model: (.+)$", RegexOptions.Multiline)]
    private static partial Regex LoadError();

    [GeneratedRegex(@"^error: (.+)$|^[\d.]+ E (?:\S+: )?(.+)$", RegexOptions.Multiline)]
    private static partial Regex OtherError();

    public async Task<FitReport> MeasureAsync(LaunchProfile profile, CancellationToken cancellationToken)
    {
        var llama = installation();
        if (!llama.HasFitParams)
            throw new FitParamsException($"{llama.FitParams} not found");

        var arguments = ArgumentBuilder.FitParams(profile);
        var key = $"{llama.BinDirectory}\n{llama.BuildStamp}\n{Stamp(profile.ModelPath)}\n{string.Join('\n', arguments)}";
        if (_cache.TryGetValue(key, out var cached))
            return cached;

        await _slots.WaitAsync(cancellationToken).ConfigureAwait(false);
        // A run that is no longer needed is left to finish: it has the GPU drivers open and should not be killed.
        return await RunAsync(llama.FitParams, arguments, key).WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<FitReport> RunAsync(string tool, IReadOnlyList<string> arguments, string key)
    {
        try
        {
            var result = await tools.RunAsync(tool, arguments, CancellationToken.None).ConfigureAwait(false);
            var report = Parse(result);
            if (_cache.Count >= MaxCached)
                _cache.Clear();
            return _cache[key] = report;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            throw new FitParamsException(ex.Message);
        }
        finally
        {
            _slots.Release();
        }
    }

    internal static FitReport Parse(ToolResult result)
    {
        var rows = Row().Matches(result.StandardOutput)
            .Select(m => new FitRow(m.Groups[1].Value, Number(m, 2), Number(m, 3), Number(m, 4)))
            .ToList();
        return result.ExitCode == 0 && rows.Count > 0
            ? new FitReport(rows)
            : throw new FitParamsException(FindError(result));
    }

    private static string FindError(ToolResult result)
    {
        var output = result.StandardError + "\n" + result.StandardOutput;
        foreach (var match in (Match[])[LoadError().Match(output), OtherError().Match(output)])
        {
            if (match.Success)
                return match.Groups.Values.Skip(1).First(g => g.Success).Value.Trim();
        }
        return $"llama-fit-params: exit code {result.ExitCode}";
    }

    private static double Number(Match match, int group) =>
        double.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);

    private static long Stamp(string path) => File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : 0;
}
