using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using LlamaShepherd.Core.Gguf;
using LlamaShepherd.Core.Launch;
using LlamaShepherd.Core.Source;

namespace LlamaShepherd.Core.Runtime;

/// <summary>The conversion of a GGUF into a container failed; the message tells why.</summary>
public sealed class ConversionException(string message) : Exception(message);

/// <summary>
/// radiance serves a GGUF only with plain float tensors; a quantized one is converted with <c>rad-convert</c> into a
/// <c>.rad</c> container once, and kept in a cache for the following starts.
/// </summary>
/// <param name="directory">The cache; by default below the cache directory of the user.</param>
public sealed class RadConversion(ICommandRunner commands, string? directory = null)
{
    private const string PartialSuffix = ".partial";

    private const long GiB = 1L << 30;

    public string Directory { get; } = directory ?? DefaultDirectory();

    /// <summary>F32, F16 and BF16 are served as they are.</summary>
    public static bool IsNeeded(IReadOnlyList<GgufTensor> tensors) => tensors.Any(t => t.Type is not (0 or 1 or 30));

    /// <summary>Where the container of a GGUF is kept; it changes with the file.</summary>
    public string CachePath(string gguf)
    {
        var file = new FileInfo(gguf);
        var key = string.Create(CultureInfo.InvariantCulture,
            $"{file.FullName}|{(file.Exists ? file.Length : 0)}|{(file.Exists ? file.LastWriteTimeUtc.Ticks : 0)}");
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..12];
        return Path.Combine(Directory, $"{Path.GetFileNameWithoutExtension(gguf)}-{hash}.rad");
    }

    public bool IsCached(string gguf) => File.Exists(CachePath(gguf));

    /// <summary>Converts, unless it was done before.</summary>
    /// <returns>The path of the container.</returns>
    /// <exception cref="ConversionException" />
    public async Task<string> ConvertAsync(RadianceInstallation radiance, string gguf, Action<string> output,
        CancellationToken cancellationToken)
    {
        var target = CachePath(gguf);
        if (File.Exists(target))
            return target;
        if (!radiance.HasConverter)
            throw new ConversionException($"rad-convert was not found: {radiance.Converter}");
        System.IO.Directory.CreateDirectory(Directory);
        var needed = (long)(new FileInfo(gguf).Length * 1.2) + GiB;
        if (new DriveInfo(Directory).AvailableFreeSpace < needed)
            throw new ConversionException(string.Create(CultureInfo.InvariantCulture,
                $"Not enough free space in {Directory}: {needed / (double)GiB:0.#} GiB are needed."));

        var partial = target + PartialSuffix;
        File.Delete(partial);
        var environment = new Dictionary<string, string>();
        if (radiance.Home is { } home)
            environment["RADIANCE_HOME"] = home;
        string[] arguments = [radiance.Converter, gguf, "-o", partial];
        output("$ " + CommandLine.Join(["nice", .. arguments]));
        try
        {
            var exitCode = await commands.RunAsync("nice", arguments, Directory, environment, output, cancellationToken)
                .ConfigureAwait(false);
            if (exitCode != 0)
                throw new ConversionException($"rad-convert failed (exit code {exitCode}).");
            File.Move(partial, target);
            return target;
        }
        finally
        {
            File.Delete(partial);
        }
    }

    /// <summary>Bytes in the cache.</summary>
    public long Size()
    {
        try
        {
            return System.IO.Directory.Exists(Directory)
                ? new DirectoryInfo(Directory).EnumerateFiles().Sum(f => f.Length)
                : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>Deletes the containers; one that is being written or served stays.</summary>
    public void Clear(IReadOnlyCollection<string> inUse)
    {
        if (!System.IO.Directory.Exists(Directory))
            return;
        foreach (var file in System.IO.Directory.EnumerateFiles(Directory, "*.rad"))
        {
            if (inUse.Contains(file))
                continue;
            try
            {
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // in use by another program
            }
        }
    }

    private static string DefaultDirectory()
    {
        var cache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        if (string.IsNullOrEmpty(cache))
            cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
        return Path.Combine(cache, "llamashepherd", "radiance");
    }
}
