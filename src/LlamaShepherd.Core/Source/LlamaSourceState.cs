using LlamaShepherd.Core.Launch;

namespace LlamaShepherd.Core.Source;

public enum SourceKind
{
    /// <summary>The directory does not exist or is empty: llama.cpp can be downloaded into it.</summary>
    Missing,

    /// <summary>A git clone of llama.cpp.</summary>
    Repository,

    /// <summary>A finished build, without the source.</summary>
    Binaries,

    /// <summary>Something else.</summary>
    Other,
}

/// <summary>Why the source cannot be updated.</summary>
public enum UpdateBlocker
{
    None,

    /// <summary>The checked out branch follows no remote branch (or no branch is checked out).</summary>
    NoUpstream,

    /// <summary>There are commits that the remote branch does not have.</summary>
    Diverged,

    /// <summary>Files were changed.</summary>
    Modified,
}

public sealed record LlamaSourceState(SourceKind Kind)
{
    public string Branch { get; init; } = "";

    /// <summary>The whole commit id.</summary>
    public string Head { get; init; } = "";

    public string ShortHead => Head.Length > 9 ? Head[..9] : Head;

    public string? Upstream { get; init; }

    public string? Remote { get; init; }

    /// <summary>Address of the remote repository, without credentials.</summary>
    public string? RemoteUrl { get; init; }

    public int Ahead { get; init; }

    /// <summary>New commits of the remote branch, as of the last fetch.</summary>
    public int Behind { get; init; }

    /// <summary>Number of changed files; new files that git does not follow are not counted.</summary>
    public int Modified { get; init; }

    public bool HasBinaries { get; init; }

    /// <summary>Version of the binaries; <c>null</c> when unknown.</summary>
    public LlamaVersion? Version { get; init; }

    /// <summary>The last build was interrupted or failed.</summary>
    public bool IsBuildIncomplete { get; init; }

    public UpdateBlocker Blocker =>
        Kind != SourceKind.Repository || Upstream is null ? UpdateBlocker.NoUpstream
        : Behind == 0 ? UpdateBlocker.None
        : Ahead > 0 ? UpdateBlocker.Diverged
        : Modified > 0 ? UpdateBlocker.Modified
        : UpdateBlocker.None;

    public bool CanUpdate => Kind == SourceKind.Repository && Behind > 0 && Blocker == UpdateBlocker.None;

    public bool IsBuildOutdated =>
        Version?.Commit is { } commit && Head.Length > 0 && !Head.StartsWith(commit, StringComparison.Ordinal);

    public bool NeedsBuild => Kind == SourceKind.Repository && (!HasBinaries || IsBuildIncomplete || IsBuildOutdated);
}

public enum SourceError
{
    /// <summary>The directory to download into is not empty.</summary>
    NotEmpty,

    /// <summary>Not enough free space; the detail is the needed number of GiB.</summary>
    DiskSpace,

    /// <summary>Programs are not installed; the detail is their list.</summary>
    MissingTools,

    /// <summary>Programs of the build directory are running; the detail is their list.</summary>
    InUse,

    /// <summary>An update is not possible.</summary>
    Blocked,

    /// <summary>A command failed; the detail is the command and its exit code.</summary>
    CommandFailed,

    /// <summary>The build ended without the needed programs.</summary>
    NoBinaries,
}

public sealed class SourceException(SourceError error, string detail = "") : Exception($"{error}: {detail}")
{
    public SourceError Error => error;

    public string Detail => detail;
}
