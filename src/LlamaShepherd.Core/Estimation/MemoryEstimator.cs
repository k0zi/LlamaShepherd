using LlamaShepherd.Core.Gguf;
using LlamaShepherd.Core.Launch;
using LlamaShepherd.Core.Models;

namespace LlamaShepherd.Core.Estimation;

/// <summary>Tells whether a configuration fits, and the largest context that does.</summary>
public sealed class MemoryEstimator(IFitMeasurer measurer)
{
    /// <summary>A context below this is not worth suggesting.</summary>
    private const int MinUsefulContext = 4096;

    /// <summary>llama-fit-params cuts the three values of a row to whole MiB.</summary>
    private const double RoundingMiB = 3;

    private const int ContextPrecision = 8192;

    private const double SharedSlackMiB = 768;

    private static readonly string[] ComparedCacheTypes = ["f16", "q8_0", "q5_0", "q4_0"];

    public async Task<MemoryEstimate> EstimateAsync(EstimateRequest request, CancellationToken cancellationToken)
    {
        var profile = request.Profile;
        if (request.Model.Kind != ModelKind.Model)
            return new MemoryEstimate { Verdict = Verdict.NotRunnable, Profile = profile };

        try
        {
            return await EstimateCoreAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (FitParamsException ex)
        {
            // Without the tool nothing is known; a message from it means that the model cannot be loaded.
            return new MemoryEstimate
            {
                Verdict = ex.Message.EndsWith("not found", StringComparison.Ordinal) ? Verdict.Unknown : Verdict.NotRunnable,
                Message = ex.Message,
                Profile = profile,
            };
        }
    }

    private async Task<MemoryEstimate> EstimateCoreAsync(EstimateRequest request, CancellationToken token)
    {
        var pools = MemoryPools.Build(request);
        var profile = await ChooseSplitAsync(request, request.Profile, pools, token).ConfigureAwait(false);
        var needs = await NeedsAsync(request, profile, token).ConfigureAwait(false);

        var (maxContext, fromModel, linear) =
            await FindMaxContextAsync(request, profile, pools, token).ConfigureAwait(false);
        var splitIsFree = request.Profile.TensorSplit.Count == 0 && profile.TensorSplit.Count > 1;
        if (splitIsFree && !request.Quick)
        {
            (maxContext, fromModel) =
                await RaiseMaxContextAsync(request, maxContext, pools, token).ConfigureAwait(false);
        }
        var verdict = Judge(pools, needs);
        LaunchProfile? suggestion = null;
        if (verdict == Verdict.DoesNotFit)
        {
            if (maxContext >= Math.Min(MinUsefulContext, Math.Max(1, request.Model.ContextLength)))
            {
                verdict = Verdict.ContextTooLarge;
            }
            else if (request.Quick)
            {
                // Without the search for a suggestion: enough memory in all, if the rest goes to the CPU.
                if (profile.Devices.Count > 0 && pools.Sum(p => needs.Total(p)) <= pools.Sum(p => p.Budget))
                    verdict = Verdict.NeedsCpu;
            }
            else if (profile.Devices.Count > 0)
            {
                suggestion = await SuggestOffloadAsync(request, pools, token).ConfigureAwait(false);
                if (suggestion is not null)
                    verdict = Verdict.NeedsCpu;
            }
        }

        return new MemoryEstimate
        {
            Verdict = verdict,
            Profile = profile,
            Devices = [.. profile.Devices.Select(id => ToDeviceNeed(request, pools, needs, id))],
            Host = ToDeviceNeed(request, pools, needs, FitReport.HostName),
            MaxContext = maxContext,
            IsMaxContextOfModel = fromModel,
            MaxContextByCacheType = CompareCacheTypes(request, profile,
                splitIsFree ? [Merge(pools, linear, maxContext, fromModel)] : pools, linear, maxContext),
            HasEstimatedParts = !needs.Extra.IsEmpty,
            IsIncomplete = needs.Extra.IsIncomplete,
            Suggestion = suggestion,
        };
    }

    // ---- Needs of one configuration ----

    private sealed record Needs(FitReport Report, FitReport? DraftReport, ExtraMemory Extra, LaunchProfile Profile)
    {
        public double Extras(string device)
        {
            var extra = Extra[device].At(Profile.ContextSize);
            if (Extra.RepeatedComputeDevice == device
                || (Extra.RepeatedComputeDevice is not null && device == FitReport.HostName))
                extra += Report[device].Compute;
            if (DraftReport is not null)
                extra += DraftReport[device].Total;
            if (device == FitReport.HostName)
                extra += Math.Max(0, Profile.CacheRamMiB);
            return extra;
        }

        public double Total(string device) => Report[device].Total + RoundingMiB + Extras(device);

        public double Total(MemoryPool pool) => pool.Members.Sum(Total);
    }

    private async Task<Needs> NeedsAsync(EstimateRequest request, LaunchProfile profile, CancellationToken token)
    {
        var main = measurer.MeasureAsync(profile, token);
        FitReport? draft = null;
        // A complete draft model can be measured like the main one, an MTP head cannot.
        if (profile.SpecType != SpeculativeType.None && request.Draft is { Kind: ModelKind.Model } draftModel)
        {
            draft = await measurer.MeasureAsync(profile with
            {
                ModelPath = draftModel.Path,
                CacheTypeK = profile.DraftCacheTypeK,
                CacheTypeV = profile.DraftCacheTypeV,
                GpuLayers = null,
                CpuMoeLayers = 0,
                KvOffload = true,
            }, token).ConfigureAwait(false);
        }
        var draftHead = request.Draft is { Kind: ModelKind.DraftHead } ? request.Draft : null;
        var extra = ExtraMemory.Compute(profile, request.Model, draftHead, request.Mmproj, LayerShares(profile));
        return new Needs(await main.ConfigureAwait(false), draft, extra, profile);
    }

    private static double[] LayerShares(LaunchProfile profile)
    {
        var count = profile.Devices.Count;
        if (profile.TensorSplit.Count != count || profile.TensorSplit.Sum() <= 0)
            return [.. Enumerable.Repeat(count == 0 ? 0 : 1.0 / count, count)];
        var total = profile.TensorSplit.Sum();
        return [.. profile.TensorSplit.Select(s => s / total)];
    }

    private static Verdict Judge(IReadOnlyList<MemoryPool> pools, Needs needs)
    {
        if (pools.All(p => needs.Total(p) <= p.Budget))
            return Verdict.Fits;
        return pools.All(p => needs.Total(p) <= p.Free) ? Verdict.Tight : Verdict.DoesNotFit;
    }

    private static DeviceNeed ToDeviceNeed(EstimateRequest request, IReadOnlyList<MemoryPool> pools, Needs needs,
        string id)
    {
        var device = request.Hardware.Devices.FirstOrDefault(d => d.Id == id);
        var pool = pools.FirstOrDefault(p => p.Contains(id));
        var row = needs.Report[id];
        return new DeviceNeed
        {
            Device = id,
            Name = device?.Name ?? "",
            Total = device?.TotalMiB ?? request.Hardware.Memory.TotalMiB,
            Free = pool?.Free ?? 0,
            Budget = pool?.Budget ?? 0,
            Model = row.Model,
            Context = row.Context,
            Compute = row.Compute,
            Extra = needs.Extras(id),
            IsIntegrated = device?.IsIntegrated ?? false,
        };
    }

    // ---- Split ----

    private async Task<LaunchProfile> ChooseSplitAsync(EstimateRequest request, LaunchProfile profile,
        IReadOnlyList<MemoryPool> pools, CancellationToken token)
    {
        if (profile.Devices.Count < 2 || profile.TensorSplit.Count == profile.Devices.Count
            || profile.SplitMode == "none")
            return profile with { TensorSplit = profile.Devices.Count < 2 ? [] : profile.TensorSplit };

        var budgets = await PlanningBudgetsAsync(request, profile, pools, token).ConfigureAwait(false);
        var split = await SplitPlanner.PlanAsync(profile, request.Model, budgets, async candidate =>
        {
            var needs = await NeedsAsync(request, profile with { TensorSplit = candidate }, token).ConfigureAwait(false);
            return [.. profile.Devices.Select(needs.Total)];
        }).ConfigureAwait(false);
        return profile with { TensorSplit = split };
    }

    // The integrated GPU is slow and has much memory: it only gets what does not fit on the graphics cards.
    private async Task<double[]> PlanningBudgetsAsync(EstimateRequest request, LaunchProfile profile,
        IReadOnlyList<MemoryPool> pools, CancellationToken token)
    {
        double[] budgets = [.. profile.Devices.Select(id => pools.First(p => p.Contains(id)).Budget)];
        bool[] shared = [.. profile.Devices.Select(id => pools.First(p => p.Contains(id)).IsSystem)];
        if (!shared.Contains(true) || !shared.Contains(false))
            return budgets;

        var needs = await NeedsAsync(request, profile, token).ConfigureAwait(false);
        var total = profile.Devices.Sum(needs.Total);
        var cards = budgets.Where((_, i) => !shared[i]).Sum();
        // Some room for the parts that depend on the split, else the cards end up slightly overcommitted.
        var rest = (Math.Max(0, total - cards) + SharedSlackMiB) / shared.Count(s => s);
        for (var i = 0; i < budgets.Length; i++)
        {
            if (shared[i])
                budgets[i] = Math.Min(budgets[i], rest);
        }
        return budgets;
    }

    // ---- Context ----

    /// <summary>Need of each device as a function of the context; the KV part separately, for other cache types.</summary>
    private sealed record LinearNeeds(IReadOnlyDictionary<string, LinearMemory> Kv,
        IReadOnlyDictionary<string, LinearMemory> Other)
    {
        public LinearMemory Total(MemoryPool pool, double kvScale)
        {
            var sum = default(LinearMemory);
            foreach (var member in pool.Members)
            {
                var kv = Kv.GetValueOrDefault(member);
                // The fixed part of the context is the recurrent state, which has no cache type.
                sum += new LinearMemory(kv.Fixed, kv.PerToken * kvScale) + Other.GetValueOrDefault(member);
            }
            return sum;
        }
    }

    private async Task<(int Context, bool FromModel, LinearNeeds Linear)> FindMaxContextAsync(EstimateRequest request,
        LaunchProfile profile, IReadOnlyList<MemoryPool> pools, CancellationToken token)
    {
        var linear = await FitLineAsync(request, profile, token).ConfigureAwait(false);
        var limit = ContextLimit(request.Model, profile);
        var context = MaxContext(pools, linear, 1, profile, limit);

        // The line is an approximation: confirm with a measurement at the result itself.
        for (var attempt = 0; attempt < 3 && context > 0; attempt++)
        {
            var needs = await NeedsAsync(request, profile with { ContextSize = context }, token).ConfigureAwait(false);
            if (pools.All(p => needs.Total(p) <= p.Budget))
                return (context, context >= limit, linear);
            var excess = pools
                .Select(p => (Over: needs.Total(p) - p.Budget, Slope: linear.Total(p, 1).PerToken))
                .Where(x => x.Over > 0 && x.Slope > 0)
                .Select(x => x.Over / x.Slope)
                .DefaultIfEmpty(context)
                .Max();
            context = RoundDown(context - excess - 256, profile);
        }
        return (Math.Max(0, context), false, linear);
    }

    private async Task<LinearNeeds> FitLineAsync(EstimateRequest request, LaunchProfile profile,
        CancellationToken token)
    {
        // Both points are above the batch size and above the window of sliding window attention.
        var limit = ContextLimit(request.Model, profile);
        var high = RoundDown(Math.Min(131072, limit), profile);
        var low = RoundDown(Math.Max(Math.Min(16384, high / 4), Math.Min(profile.BatchSize, high / 2)), profile);
        if (low <= 0 || low >= high)
            low = high / 2;

        var lowTask = NeedsAsync(request, profile with { ContextSize = low }, token);
        var b = await NeedsAsync(request, profile with { ContextSize = high }, token).ConfigureAwait(false);
        var a = await lowTask.ConfigureAwait(false);

        var kv = new Dictionary<string, LinearMemory>(StringComparer.Ordinal);
        var other = new Dictionary<string, LinearMemory>(StringComparer.Ordinal);
        foreach (var device in profile.Devices.Append(FitReport.HostName))
        {
            kv[device] = Line(a.Report[device].Context, b.Report[device].Context);
            other[device] = Line(a.Total(device) - a.Report[device].Context, b.Total(device) - b.Report[device].Context);
        }
        return new LinearNeeds(kv, other);

        LinearMemory Line(double atLow, double atHigh)
        {
            var slope = Math.Max(0, (atHigh - atLow) / (high - low));
            return new LinearMemory(atHigh - slope * high, slope);
        }
    }

    private static int MaxContext(IReadOnlyList<MemoryPool> pools, LinearNeeds linear, double kvScale,
        LaunchProfile profile, int limit)
    {
        double context = limit;
        foreach (var pool in pools)
        {
            var need = linear.Total(pool, kvScale);
            if (need.Fixed > pool.Budget)
                return 0;
            if (need.PerToken > 0)
                context = Math.Min(context, (pool.Budget - need.Fixed) / need.PerToken);
        }
        return RoundDown(context, profile);
    }

    private static IReadOnlyDictionary<string, int> CompareCacheTypes(EstimateRequest request, LaunchProfile profile,
        IReadOnlyList<MemoryPool> pools, LinearNeeds linear, int maxContext)
    {
        var current = GgmlTypes.BytesPerElement(profile.CacheTypeK) + GgmlTypes.BytesPerElement(profile.CacheTypeV);
        var limit = ContextLimit(request.Model, profile);
        return ComparedCacheTypes.ToDictionary(type => type,
            type => type == profile.CacheTypeK && type == profile.CacheTypeV
                ? maxContext
                : MaxContext(pools, linear, 2 * GgmlTypes.BytesPerElement(type) / current, profile, limit));
    }

    // What a split chosen for each context can reach. Layers are not divisible, so the sum of the budgets cannot be
    // used up: it is corrected with the context that was found for the current cache type.
    private static MemoryPool Merge(IReadOnlyList<MemoryPool> pools, LinearNeeds linear, int maxContext,
        bool fromModel)
    {
        var used = pools.Where(p => p.Members.Any(m => m != FitReport.HostName)).ToList();
        var merged = new MemoryPool([.. used.SelectMany(p => p.Members)], used.Sum(p => p.Free),
            used.Sum(p => p.Budget), false);
        return fromModel || maxContext == 0
            ? merged
            : merged with { Budget = linear.Total(merged, 1).At(maxContext) };
    }

    /// <summary>
    /// The split that balances the requested context is not the best one for the largest context: tries larger ones
    /// with a split of their own.
    /// </summary>
    private async Task<(int Context, bool FromModel)> RaiseMaxContextAsync(EstimateRequest request, int known,
        IReadOnlyList<MemoryPool> pools, CancellationToken token)
    {
        var limit = RoundDown(ContextLimit(request.Model, request.Profile), request.Profile);
        int low = known, high = limit;
        for (var attempt = 0; attempt < 5 && high - low > ContextPrecision; attempt++)
        {
            var context = attempt == 0 ? limit : RoundDown((low + high) / 2.0, request.Profile);
            var candidate = await ChooseSplitAsync(request, request.Profile with { ContextSize = context }, pools, token)
                .ConfigureAwait(false);
            var needs = await NeedsAsync(request, candidate, token).ConfigureAwait(false);
            if (pools.All(p => needs.Total(p) <= p.Budget))
                low = context;
            else
                high = context;
        }
        return (low, low >= limit);
    }

    /// <summary>The trained context; without the unified KV cache every slot has one.</summary>
    private static int ContextLimit(ModelEntry model, LaunchProfile profile)
    {
        long trained = model.ContextLength > 0 ? model.ContextLength : 131072;
        return (int)Math.Min(profile.KvUnified ? trained : trained * Math.Max(1, profile.Parallel), int.MaxValue / 2);
    }

    // llama.cpp rounds the context (of each slot) up to 256.
    private static int RoundDown(double context, LaunchProfile profile)
    {
        var step = 256 * (profile.KvUnified ? 1 : Math.Max(1, profile.Parallel));
        return context <= 0 ? 0 : (int)(context / step) * step;
    }

    // ---- Partly on the CPU ----

    /// <summary>The configuration with the most layers (or MoE experts) on the GPUs that fits.</summary>
    private async Task<LaunchProfile?> SuggestOffloadAsync(EstimateRequest request, IReadOnlyList<MemoryPool> pools,
        CancellationToken token)
    {
        var model = request.Model;
        var basis = request.Profile with
        {
            ContextSize = RoundDown(Math.Clamp(request.Profile.ContextSize, MinUsefulContext, 32768), request.Profile),
            TensorSplit = [],
            GpuLayers = null,
            CpuMoeLayers = 0,
        };
        // A model with fewer trained tokens than the minimum.
        if (model.ContextLength > 0 && basis.ContextSize > ContextLimit(model, basis))
            basis = basis with { ContextSize = ContextLimit(model, basis) };

        Func<int, LaunchProfile> variant = model.IsMoe
            ? onCpu => basis with { CpuMoeLayers = onCpu }
            : onCpu => basis with { GpuLayers = model.BlockCount + 1 - onCpu };

        // Binary search for the fewest layers on the CPU.
        LaunchProfile? best = null;
        int low = 1, high = model.BlockCount;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            var candidate = await ChooseSplitAsync(request, variant(middle), pools, token).ConfigureAwait(false);
            var needs = await NeedsAsync(request, candidate, token).ConfigureAwait(false);
            if (pools.All(p => needs.Total(p) <= p.Budget))
            {
                best = variant(middle);
                high = middle - 1;
            }
            else
            {
                low = middle + 1;
            }
        }
        return best;
    }
}
