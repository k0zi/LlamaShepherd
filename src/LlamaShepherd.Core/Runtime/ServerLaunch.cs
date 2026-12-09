using System.Diagnostics;
using LlamaShepherd.Core.Launch;

namespace LlamaShepherd.Core.Runtime;

/// <summary>The process of a server.</summary>
/// <param name="Environment">Set in addition to that of the application.</param>
public sealed record ServerCommand(string FileName, IReadOnlyList<string> Arguments,
    IReadOnlyDictionary<string, string> Environment, string WorkingDirectory)
{
    public string Text => CommandLine.Join([FileName, .. Arguments]);

    internal ProcessStartInfo ToStartInfo()
    {
        var info = new ProcessStartInfo(FileName, Arguments)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = WorkingDirectory,
        };
        LlamaInstallation.CleanEnvironment(info);
        foreach (var (name, value) in Environment)
            info.Environment[name] = value;
        return info;
    }
}

/// <summary>How to start the server of one engine.</summary>
/// <param name="Server">The program; it cannot be started while it is built.</param>
/// <param name="Preview">What will be run, to show before.</param>
/// <param name="Prepares">There is work before the start that may take long (a conversion).</param>
/// <param name="PrepareAsync">Does that work, writes to the log, and tells what to run.</param>
public sealed record ServerLaunch(string Server, string Preview, bool Prepares,
    Func<Action<string>, CancellationToken, Task<ServerCommand>> PrepareAsync)
{
    public static ServerLaunch LlamaCpp(LlamaInstallation llama, LaunchProfile profile)
    {
        var environment = new Dictionary<string, string>();
        if (!string.IsNullOrEmpty(profile.ApiKey))
            environment["LLAMA_API_KEY"] = profile.ApiKey; // the command line is visible to every user
        var command = new ServerCommand(llama.Server, ArgumentBuilder.Server(profile), environment,
            Path.GetDirectoryName(profile.ModelPath) ?? "");
        return new ServerLaunch(llama.Server, command.Text, false, (_, _) => Task.FromResult(command));
    }

    /// <param name="convert">The GGUF has quantized tensors, so radiance serves a converted container.</param>
    /// <param name="configDirectory">Where the YAML file is written.</param>
    public static ServerLaunch Radiance(RadianceInstallation radiance, LaunchProfile profile, RadianceOptions options,
        RadConversion conversion, bool convert, string configDirectory)
    {
        var config = Path.Combine(configDirectory, $"radiance-{profile.Port}.yaml");
        var environment = new Dictionary<string, string>();
        if (radiance.Home is { } home)
            environment["RADIANCE_HOME"] = home;
        if (!string.IsNullOrEmpty(profile.ApiKey))
            environment[RadianceConfig.ApiKeyVariable] = profile.ApiKey;
        var command = new ServerCommand(radiance.Server, ["--config", config], environment,
            Path.GetDirectoryName(profile.ModelPath) ?? "");

        var served = convert ? conversion.CachePath(profile.ModelPath) : profile.ModelPath;
        var preview = $"{command.Text}\n\n# {config}\n{RadianceConfig.Build(profile, served, options)}";
        var prepares = convert && !conversion.IsCached(profile.ModelPath);
        return new ServerLaunch(radiance.Server, preview, prepares, async (output, cancellationToken) =>
        {
            var model = convert
                ? await conversion.ConvertAsync(radiance, profile.ModelPath, output, cancellationToken).ConfigureAwait(false)
                : profile.ModelPath;
            var yaml = RadianceConfig.Build(profile, model, options);
            await WritePrivateAsync(config, yaml).ConfigureAwait(false);
            foreach (var line in yaml.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                output("  " + line);
            return command;
        });
    }

    /// <summary>Only the user can read it.</summary>
    private static async Task WritePrivateAsync(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        File.Delete(temporary);
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
        };
        await using (var stream = new FileStream(temporary, options))
        await using (var writer = new StreamWriter(stream))
            await writer.WriteAsync(content).ConfigureAwait(false);
        File.Move(temporary, path, overwrite: true);
    }
}
