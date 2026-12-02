using Avalonia;
using KD.Avalonia.Rice;
using KD.Avalonia.Rice.Options;
using KD.Avalonia.Rice.Theming;
using LlamaShepherd.App.Localization;
using LlamaShepherd.App.Resources;
using LlamaShepherd.Core.Settings;

namespace LlamaShepherd.App;

internal static class Program
{
    public static SettingsStore Settings { get; } = new();

    [STAThread]
    public static void Main(string[] args)
    {
        Localizer.Instance.Load(Settings);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace()
            .UseRice(options =>
            {
                options.AppInfo = new RiceAppInfo
                {
                    AppId = "llamashepherd",
                    Name = "LlamaShepherd",
                    Author = "k0zi",
                    Description = Strings.AppDescription,
                    IconUri = "avares://LlamaShepherd/Assets/icon.png",
                };
                options.SupportedThemes = BuiltInThemes.All;
                options.DefaultThemeId = BuiltInThemes.Ubuntu.Id;
            });
}
