using System.Text.Json;
using LlamaShepherd.Core.Launch;

namespace LlamaShepherd.Core.Settings;

/// <summary>Loads and saves the settings; the API key is in the file, so only the user can read it.</summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    private readonly Lock _lock = new();
    private readonly string _path;
    private readonly string _home;

    /// <param name="home">Home directory that the defaults are in.</param>
    public SettingsStore(string? path = null, string? home = null)
    {
        _home = home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "llamashepherd", "settings.json");
        Current = Read();
    }

    public AppSettings Current { get; private set; }

    public event EventHandler? Changed;

    public void Update(Func<AppSettings, AppSettings> change)
    {
        lock (_lock)
        {
            Current = change(Current);
            Write(Current);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private AppSettings Read()
    {
        try
        {
            if (File.Exists(_path)
                && JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path), Options) is { } settings)
                return Migrate(settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Keep the unreadable file for the user, and start with the defaults.
            TryBackup();
        }
        return Defaults();
    }

    private AppSettings Defaults()
    {
        var models = Path.Combine(_home, "Develop", "ai-models", "coders");
        return Migrate(new AppSettings
        {
            ModelDirectories = Directory.Exists(models) ? [models] : [],
            LlamaBinDirectory = Path.Combine(_home, "Apps", "llama.cpp", "bin"),
        });
    }

    /// <summary>
    /// Uses the source tree of llama.cpp when there is one, else the binaries that were set until now; radiance is
    /// looked for (or downloaded to) beside the source of llama.cpp.
    /// </summary>
    private AppSettings Migrate(AppSettings settings)
    {
        if (string.IsNullOrEmpty(settings.RadianceDirectory))
            settings = settings with { RadianceDirectory = Path.Combine(_home, "Develop", "GitHub", "radiance") };
        if (string.IsNullOrEmpty(settings.LlamaDirectory))
        {
            var source = Path.Combine(_home, "Develop", "GitHub", "llama.cpp");
            var useOld = !LlamaInstallation.IsSource(source)
                && settings.LlamaBinDirectory is { Length: > 0 } old && new LlamaInstallation(old).HasServer;
            settings = settings with { LlamaDirectory = useOld ? settings.LlamaBinDirectory! : source };
        }
        return settings with { LlamaBinDirectory = null };
    }

    private void Write(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temporary = _path + ".tmp";
            File.Delete(temporary);
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            };
            using (var stream = new FileStream(temporary, options))
                JsonSerializer.Serialize(stream, settings, Options);
            File.Move(temporary, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the settings still apply for this session
        }
    }

    private void TryBackup()
    {
        try
        {
            File.Copy(_path, _path + ".bak", overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // nothing more can be done
        }
    }
}
