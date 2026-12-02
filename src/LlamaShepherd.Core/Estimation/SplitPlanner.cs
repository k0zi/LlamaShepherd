using LlamaShepherd.Core.Launch;
using LlamaShepherd.Core.Models;

namespace LlamaShepherd.Core.Estimation;

/// <summary>
/// Distributes the layers over the selected devices. The result are whole layer counts, which llama.cpp takes as
/// exact boundaries: starts with the size of the layers in the file, then moves layers as long as the measured need
/// gets more balanced.
/// </summary>
public static class SplitPlanner
{
    private const int MaxRounds = 6;

    /// <param name="free">Memory for the planner to use per device, in the order of the profile's devices.</param>
    /// <param name="need">Measures the need per device for a split.</param>
    public static async Task<IReadOnlyList<double>> PlanAsync(LaunchProfile profile, ModelEntry model,
        IReadOnlyList<double> budgets, Func<IReadOnlyList<double>, Task<IReadOnlyList<double>>> need)
    {
        var units = UnitSizes(profile, model);
        if (units.Length == 0)
            return Enumerable.Repeat(1.0, profile.Devices.Count).ToList();

        var averageMiB = Math.Max(1, units.Average());
        var counts = InitialCounts(units, budgets);
        var best = counts;
        var bestSlack = double.NegativeInfinity;
        var tried = new HashSet<string>(StringComparer.Ordinal);

        for (var round = 0; round < MaxRounds && tried.Add(string.Join(',', counts)); round++)
        {
            var needed = await need([.. counts.Select(c => (double)c)]).ConfigureAwait(false);
            var slack = needed.Select((n, i) => budgets[i] - n).ToArray();
            if (slack.Min() > bestSlack)
            {
                bestSlack = slack.Min();
                best = counts;
            }

            var tightest = Array.IndexOf(slack, slack.Min());
            var loosest = Array.IndexOf(slack, slack.Max());
            var move = (int)Math.Round((slack[loosest] - slack[tightest]) / 2 / averageMiB);
            move = Math.Min(move, counts[tightest]);
            if (move < 1)
                break;
            counts = [.. counts];
            counts[tightest] -= move;
            counts[loosest] += move;
        }
        return [.. best.Select(c => (double)c)];
    }

    /// <summary>MiB of each layer on the GPUs, the output layer last.</summary>
    internal static double[] UnitSizes(LaunchProfile profile, ModelEntry model)
    {
        var total = model.BlockCount + 1;
        var offloaded = Math.Min(profile.GpuLayers ?? total, total);
        if (model.BlockCount == 0 || offloaded <= 0)
            return [];
        var sizes = new double[total];
        var firstMtp = model.BlockCount - model.NextnLayers;
        var hasOutput = model.Tensors.Any(t => t.Name == "output.weight");
        foreach (var tensor in model.Tensors)
        {
            var unit = tensor.Layer ?? model.BlockCount;
            if (unit >= total || (tensor.Layer >= firstMtp && profile.SpecType != SpeculativeType.DraftMtp))
                continue;
            if (tensor.IsExpert && unit < profile.CpuMoeLayers)
                continue;
            if (tensor.Layer is null && !tensor.Name.StartsWith(hasOutput ? "output" : "token_embd", StringComparison.Ordinal))
                continue;
            sizes[unit] += tensor.Bytes / (1024.0 * 1024.0);
        }
        return sizes[(total - offloaded)..];
    }

    // Contiguous ranges whose sizes follow the budgets.
    internal static int[] InitialCounts(double[] units, IReadOnlyList<double> budgets)
    {
        var counts = new int[budgets.Count];
        var totalBudget = budgets.Sum();
        if (totalBudget <= 0)
        {
            for (var i = 0; i < units.Length; i++)
                counts[i * counts.Length / units.Length]++;
            return counts;
        }

        var totalSize = Math.Max(units.Sum(), 1e-9);
        var device = 0;
        var limit = budgets[0] / totalBudget;
        double placed = 0;
        foreach (var size in units)
        {
            // A layer belongs to the device that has its middle.
            while (device < counts.Length - 1 && (placed + size / 2) / totalSize > limit)
                limit += budgets[++device] / totalBudget;
            counts[device]++;
            placed += size;
        }
        return counts;
    }
}
