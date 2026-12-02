using System.Globalization;

namespace LlamaShepherd.App.ViewModels;

internal static class Format
{
    public static string GiB(double mib) => (mib / 1024).ToString("0.0", CultureInfo.CurrentCulture) + " GiB";

    public static string FileSize(long bytes) => GiB(bytes / (1024.0 * 1024.0));

    public static string Tokens(int tokens) => tokens.ToString("N0", CultureInfo.CurrentCulture);

    /// <summary>E.g. "256k".</summary>
    public static string ShortTokens(int tokens) =>
        tokens >= 1024 ? (tokens / 1024).ToString(CultureInfo.InvariantCulture) + "k"
            : tokens.ToString(CultureInfo.InvariantCulture);
}
