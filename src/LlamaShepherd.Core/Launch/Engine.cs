namespace LlamaShepherd.Core.Launch;

/// <summary>The programs a model can be served with.</summary>
public static class Engine
{
    public const string LlamaCpp = "llama.cpp";
    public const string Radiance = "radiance";

    public static IReadOnlyList<string> All { get; } = [LlamaCpp, Radiance];
}

/// <summary>The binaries of an engine in one directory.</summary>
public interface IEngineInstallation
{
    string BinDirectory { get; }

    /// <summary>The program that serves the models.</summary>
    string Server { get; }

    bool HasServer { get; }

    /// <summary>All programs that a build must leave behind are there.</summary>
    bool IsComplete { get; }
}
