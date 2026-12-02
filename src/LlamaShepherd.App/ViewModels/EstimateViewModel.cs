using KD.Avalonia.Rice.Controls;
using LlamaShepherd.App.Resources;
using LlamaShepherd.Core.Estimation;
using LlamaShepherd.Core.Launch;

namespace LlamaShepherd.App.ViewModels;

/// <summary>One bar of the estimate.</summary>
/// <param name="split">Layers on the device, or its part as a text.</param>
public sealed class DeviceNeedViewModel(DeviceNeed need, string? split)
{
    public DeviceNeed Need => need;

    public string Title => need.Device == FitReport.HostName ? Strings.SystemMemory
        : $"{need.Device} · {need.Name.Split(" (")[0]}";

    public string? SplitText => split;

    /// <summary>What others use; on the system memory this is what is not available.</summary>
    public double Used => Math.Max(0, need.Total - need.Free);

    public double Total => need.Total;

    public double Model => need.Model;

    public double Context => need.Context;

    public double Compute => need.Compute;

    public double Extra => need.Extra;

    public double Budget => Used + need.Budget;

    public bool IsOver => need.Needed > need.Free;

    public string Summary => string.Format(Strings.NeedOfFree, Format.GiB(need.Needed), Format.GiB(need.Free));

    /// <summary>The values behind the bar.</summary>
    public string Breakdown
    {
        get
        {
            var parts = new List<string>
            {
                $"{Strings.SegmentModel} {Format.GiB(need.Model)}",
                $"{Strings.SegmentContext} {Format.GiB(need.Context)}",
                $"{Strings.SegmentCompute} {Format.GiB(need.Compute)}",
            };
            if (need.Extra > 0)
                parts.Add($"{Strings.SegmentExtra} {Format.GiB(need.Extra)}");
            return string.Join(" · ", parts);
        }
    }
}

public sealed record CacheTypeContext(string Type, string Context, bool IsCurrent);

/// <summary>An estimate in texts.</summary>
public sealed class EstimateViewModel(MemoryEstimate estimate, LaunchProfile requested)
{
    public MemoryEstimate Estimate => estimate;

    public InfoBarKind Kind => VerdictTexts.Kind(estimate.Verdict);

    public string Title => VerdictTexts.Title(estimate.Verdict);

    public string Message => estimate.Verdict switch
    {
        Verdict.Fits => string.Format(Strings.MessageFits, Format.Tokens(requested.ContextSize)),
        Verdict.Tight => Strings.MessageTight,
        Verdict.ContextTooLarge => string.Format(Strings.MessageContextTooLarge, Format.Tokens(estimate.MaxContext)),
        Verdict.NeedsCpu => estimate.Suggestion is { CpuMoeLayers: > 0 } moe
            ? string.Format(Strings.MessageNeedsCpuMoe, moe.CpuMoeLayers, Format.Tokens(moe.ContextSize))
            : string.Format(Strings.MessageNeedsCpu, estimate.Suggestion?.GpuLayers,
                Format.Tokens(estimate.Suggestion?.ContextSize ?? 0)),
        Verdict.DoesNotFit => Strings.MessageDoesNotFit,
        _ => estimate.Message ?? "",
    };

    public IReadOnlyList<DeviceNeedViewModel> Devices { get; } =
    [
        .. estimate.Devices.Select((d, i) => new DeviceNeedViewModel(d, SplitText(estimate, requested, i))),
        .. estimate.Host is { } host ? [new DeviceNeedViewModel(host, null)] : Array.Empty<DeviceNeedViewModel>(),
    ];

    public bool HasDevices => Devices.Count > 0;

    public bool HasMaxContext => estimate.MaxContext > 0;

    public string MaxContextText => Format.Tokens(estimate.MaxContext);

    public string MaxContextHint => estimate.IsMaxContextOfModel ? Strings.MaxContextOfModel
        : requested.Parallel > 1 && !requested.KvUnified
            ? string.Format(Strings.MaxContextPerSlot, Format.Tokens(estimate.MaxContext / requested.Parallel))
            : Strings.MaxContextByMemory;

    public bool CanApplyMaxContext => HasMaxContext && estimate.MaxContext != requested.ContextSize;

    public bool HasSuggestion => estimate.Suggestion is not null;

    public IReadOnlyList<CacheTypeContext> CacheTypes { get; } =
    [
        .. estimate.MaxContextByCacheType.Where(c => c.Value > 0).Select(c => new CacheTypeContext(c.Key,
            Format.Tokens(c.Value), c.Key == requested.CacheTypeK && c.Key == requested.CacheTypeV)),
    ];

    public bool HasCacheTypes => CacheTypes.Count > 0;

    public string? Note => estimate.IsIncomplete ? Strings.NoteIncomplete
        : estimate.HasEstimatedParts ? Strings.NoteEstimated
        : null;

    public bool HasNote => Note is not null;

    /// <summary>A planned split counts layers, one that was entered is only a proportion.</summary>
    private static string? SplitText(MemoryEstimate estimate, LaunchProfile requested, int device)
    {
        var split = estimate.Profile.TensorSplit;
        if (split.Count != estimate.Devices.Count || split.Sum() <= 0)
            return null;
        return requested.TensorSplit.Count > 0
            ? $"{100 * split[device] / split.Sum():0} %"
            : string.Format(Strings.LayersOnDevice, split[device]);
    }
}
