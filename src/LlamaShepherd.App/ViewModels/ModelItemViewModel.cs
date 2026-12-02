using CommunityToolkit.Mvvm.ComponentModel;
using KD.Avalonia.Rice.Controls;
using LlamaShepherd.App.Resources;
using LlamaShepherd.Core.Estimation;
using LlamaShepherd.Core.Models;

namespace LlamaShepherd.App.ViewModels;

/// <summary>A row of the model list.</summary>
public sealed partial class ModelItemViewModel(ModelEntry entry) : ObservableObject
{
    public ModelEntry Entry => entry;

    public string Name => entry.Name;

    public string Details
    {
        get
        {
            var parts = new List<string> { Format.FileSize(entry.SizeBytes) };
            if (entry.Quantization.Length > 0)
                parts.Add(entry.Quantization);
            if (entry.Architecture.Length > 0)
                parts.Add(entry.Architecture);
            if (entry.ContextLength > 0 && entry.Kind == ModelKind.Model)
                parts.Add(Format.ShortTokens(entry.ContextLength));
            if (entry.IsMoe)
                parts.Add("MoE");
            if (entry.HasEmbeddedMtp)
                parts.Add("MTP");
            return string.Join(" · ", parts);
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Badge), nameof(BadgeToolTip), nameof(IsGood), nameof(IsWarning), nameof(IsBad))]
    private MemoryEstimate? _estimate;

    public string Badge => VerdictTexts.Badge(entry, Estimate);

    public string? BadgeToolTip => entry.Kind == ModelKind.Model
        ? Estimate is null ? null : VerdictTexts.Title(Estimate.Verdict)
        : VerdictTexts.KindText(entry);

    public bool IsGood => entry.Kind == ModelKind.Model && Estimate?.Verdict is Verdict.Fits;

    public bool IsWarning => entry.Kind == ModelKind.Model
        && Estimate?.Verdict is Verdict.Tight or Verdict.ContextTooLarge or Verdict.NeedsCpu;

    public bool IsBad => entry.Kind == ModelKind.Broken
        || (entry.Kind == ModelKind.Model && Estimate?.Verdict is Verdict.DoesNotFit or Verdict.NotRunnable);

    public void RefreshTexts()
    {
        OnPropertyChanged(nameof(Badge));
        OnPropertyChanged(nameof(BadgeToolTip));
    }
}

/// <summary>Texts of the estimates.</summary>
internal static class VerdictTexts
{
    public static string Title(Verdict verdict) => verdict switch
    {
        Verdict.Fits => Strings.VerdictFits,
        Verdict.Tight => Strings.VerdictTight,
        Verdict.ContextTooLarge => Strings.VerdictContextTooLarge,
        Verdict.NeedsCpu => Strings.VerdictNeedsCpu,
        Verdict.DoesNotFit => Strings.VerdictDoesNotFit,
        Verdict.NotRunnable => Strings.VerdictNotRunnable,
        _ => Strings.VerdictUnknown,
    };

    public static InfoBarKind Kind(Verdict verdict) => verdict switch
    {
        Verdict.Fits => InfoBarKind.Success,
        Verdict.DoesNotFit or Verdict.NotRunnable => InfoBarKind.Error,
        Verdict.Unknown => InfoBarKind.Info,
        _ => InfoBarKind.Warning,
    };

    public static string Badge(ModelEntry entry, MemoryEstimate? estimate) => entry.Kind switch
    {
        ModelKind.Mmproj => "mmproj",
        ModelKind.DraftHead => "draft",
        ModelKind.Broken => Strings.BadgeBroken,
        _ => estimate?.Verdict switch
        {
            null => "…",
            Verdict.Fits or Verdict.Tight or Verdict.ContextTooLarge => "≤ " + Format.ShortTokens(estimate.MaxContext),
            Verdict.NeedsCpu => Strings.BadgeNeedsCpu,
            Verdict.DoesNotFit => Strings.BadgeTooLarge,
            Verdict.NotRunnable => Strings.BadgeNotRunnable,
            _ => "?",
        },
    };

    public static string KindText(ModelEntry entry) => entry.Problem switch
    {
        ModelProblem.Truncated => Strings.ProblemTruncated,
        ModelProblem.MissingShards => Strings.ProblemMissingShards,
        ModelProblem.Unreadable => string.Format(Strings.ProblemUnreadable, entry.ProblemDetail),
        _ => entry.Kind == ModelKind.Mmproj ? Strings.KindMmproj : Strings.KindDraftHead,
    };
}
