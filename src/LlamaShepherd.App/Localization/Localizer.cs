using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using KD.Avalonia.Rice;
using LlamaShepherd.App.Resources;
using LlamaShepherd.Core.Settings;

namespace LlamaShepherd.App.Localization;

/// <param name="Code">Culture name of the satellite resources, e.g. "hu".</param>
/// <param name="NativeName">The name of the language in itself, e.g. "Magyar".</param>
public sealed record Language(string Code, string NativeName);

/// <summary>
/// The UI language. Texts bound with <see cref="TrExtension"/> follow it immediately; texts built in code are
/// refreshed through <see cref="LanguageChanged"/>.
/// </summary>
public sealed class Localizer : ObservableObject
{
    private SettingsStore? _settings;

    private Localizer()
    {
    }

    /// <summary>The first one (English) is the default.</summary>
    public static IReadOnlyList<Language> Languages { get; } = [new("en", "English"), new("hu", "Magyar")];

    // After Languages: the constructor reads it.
    public static Localizer Instance { get; } = new();

    public Language Language { get; private set; } = Languages[0];

    public event EventHandler? LanguageChanged;

    public string this[string key] => Strings.ResourceManager.GetString(key, CultureInfo.CurrentUICulture) ?? key;

    /// <summary>Applies the saved language, else that of the system.</summary>
    public void Load(SettingsStore settings)
    {
        _settings = settings;
        var code = settings.Current.Language ?? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        Apply(Languages.FirstOrDefault(l => l.Code == code) ?? Languages[0]);
    }

    /// <summary>Switches the UI language and saves the choice.</summary>
    public void SetLanguage(Language language)
    {
        if (language == Language)
            return;
        Apply(language);
        _settings?.Update(s => s with { Language = language.Code });
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Apply(Language language)
    {
        var culture = CultureInfo.GetCultureInfo(language.Code);
        CultureInfo.CurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        Language = language;

        RiceStrings.About = Strings.About;
        RiceStrings.Author = Strings.Author;
        RiceStrings.Version = Strings.Version;
        RiceStrings.Close = Strings.Close;
        RiceStrings.Cancel = Strings.Cancel;
        RiceStrings.Theme = Strings.Theme;
        RiceStrings.ThemeSettings = Strings.ThemeSettings;
        RiceStrings.ToggleTheme = Strings.ToggleTheme;
        RiceStrings.LightVariant = Strings.LightVariant;
        RiceStrings.DarkVariant = Strings.DarkVariant;
        RiceStrings.Minimize = Strings.Minimize;
        RiceStrings.Maximize = Strings.Maximize;
        RiceStrings.Restore = Strings.Restore;
        RiceStrings.CollapseMenu = Strings.CollapseMenu;
        RiceStrings.ExpandMenu = Strings.ExpandMenu;
        OnPropertyChanged(nameof(Language));
    }
}
