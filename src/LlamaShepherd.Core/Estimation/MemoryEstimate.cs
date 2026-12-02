using LlamaShepherd.Core.Launch;

namespace LlamaShepherd.Core.Estimation;

public enum Verdict
{
    /// <summary>Could not be determined.</summary>
    Unknown,

    /// <summary>Fits with the configured reserve.</summary>
    Fits,

    /// <summary>Fits, but uses (part of) the reserve.</summary>
    Tight,

    /// <summary>Fits with a smaller context only.</summary>
    ContextTooLarge,

    /// <summary>Fits when a part of the model is in the system memory.</summary>
    NeedsCpu,

    DoesNotFit,

    /// <summary>llama.cpp cannot load it at all.</summary>
    NotRunnable,
}

/// <summary>Need and supply of one device, or of the system memory, in MiB.</summary>
public sealed record DeviceNeed
{
    public required string Device { get; init; }

    public string Name { get; init; } = "";

    public double Total { get; init; }

    /// <summary>Free now, without what instances that are still loading will take.</summary>
    public double Free { get; init; }

    /// <summary><see cref="Free"/> without the reserve.</summary>
    public double Budget { get; init; }

    public double Model { get; init; }

    public double Context { get; init; }

    public double Compute { get; init; }

    /// <summary>Projector, draft model and MTP: estimated, not measured.</summary>
    public double Extra { get; init; }

    public bool IsIntegrated { get; init; }

    public double Needed => Model + Context + Compute + Extra;
}

public sealed record MemoryEstimate
{
    public required Verdict Verdict { get; init; }

    /// <summary>Message of llama.cpp, for <see cref="Verdict.NotRunnable"/> and <see cref="Verdict.Unknown"/>.</summary>
    public string? Message { get; init; }

    /// <summary>The profile with the split that was used for the estimate.</summary>
    public required LaunchProfile Profile { get; init; }

    public IReadOnlyList<DeviceNeed> Devices { get; init; } = [];

    public DeviceNeed? Host { get; init; }

    /// <summary>The largest context that fits; 0 when none does.</summary>
    public int MaxContext { get; init; }

    /// <summary>The model itself allows no more than <see cref="MaxContext"/>.</summary>
    public bool IsMaxContextOfModel { get; init; }

    /// <summary>The same for other KV cache types.</summary>
    public IReadOnlyDictionary<string, int> MaxContextByCacheType { get; init; } = new Dictionary<string, int>();

    /// <summary>A part of the numbers is computed here instead of measured by llama.cpp.</summary>
    public bool HasEstimatedParts { get; init; }

    /// <summary>The projector, draft or MTP memory is not part of the numbers.</summary>
    public bool IsIncomplete { get; init; }

    /// <summary>Configuration that fits, for <see cref="Verdict.NeedsCpu"/>.</summary>
    public LaunchProfile? Suggestion { get; init; }

    public bool CanStart => Verdict is Verdict.Fits or Verdict.Tight or Verdict.Unknown;
}

/// <summary>What the estimate is made for.</summary>
/// <param name="Pending">MiB per device that instances which are still loading will take.</param>
/// <param name="Quick">Skip what needs many measurements: the best split for the largest context and the suggestion to
/// use the CPU. For overviews of many models.</param>
public sealed record EstimateRequest(LaunchProfile Profile, Models.ModelEntry Model, Models.ModelEntry? Draft,
    Models.ModelEntry? Mmproj, Devices.HardwareSnapshot Hardware, Settings.AppSettings Settings,
    IReadOnlyDictionary<string, double> Pending, bool Quick = false);
