using KD.Avalonia.Rice.Controls;
using LlamaShepherd.App.Services;
using LlamaShepherd.App.ViewModels;
using LlamaShepherd.Core.Devices;
using LlamaShepherd.Core.Estimation;
using LlamaShepherd.Core.Launch;
using LlamaShepherd.Core.Runtime;
using LlamaShepherd.Core.Source;
using Microsoft.Extensions.DependencyInjection;

namespace LlamaShepherd.App;

internal static class CompositionRoot
{
    public static ServiceProvider Build(RiceWindow mainWindow)
    {
        var services = new ServiceCollection();
        services.AddSingleton(Program.Settings);
        services.AddSingleton<BuildGate>();
        services.AddSingleton<IToolRunner>(sp => new ToolRunner(sp.GetRequiredService<BuildGate>()));
        services.AddSingleton<ICommandRunner, CommandRunner>();
        foreach (var engine in EngineDefinition.All)
        {
            services.AddKeyedSingleton(engine.Name, (sp, _) => new EngineSource(engine, sp.GetRequiredService<IToolRunner>(),
                sp.GetRequiredService<ICommandRunner>(), sp.GetRequiredService<BuildGate>()));
            var settings = engine == EngineDefinition.Radiance ? EngineSettings.Radiance : EngineSettings.LlamaCpp;
            services.AddKeyedSingleton(engine.Name, (sp, key) => new EngineSourceViewModel(
                sp.GetRequiredService<Workspace>(), sp.GetRequiredService<IDialogService>(),
                sp.GetRequiredKeyedService<EngineSource>(key), settings));
        }
        services.AddSingleton(sp => new RadConversion(sp.GetRequiredService<ICommandRunner>()));
        services.AddSingleton(sp => new DeviceService(sp.GetRequiredService<IToolRunner>()));
        services.AddSingleton<Workspace>();
        services.AddSingleton<IFitMeasurer>(sp => new FitParamsRunner(sp.GetRequiredService<IToolRunner>(),
            () => sp.GetRequiredService<Workspace>().Llama));
        services.AddSingleton<MemoryEstimator>();
        services.AddSingleton(sp => new InstanceManager(sp.GetRequiredService<BuildGate>()));

        services.AddSingleton<IDialogService>(new DialogService(mainWindow));
        services.AddSingleton<MainWindowViewModel>();
        services.AddSingleton<LaunchViewModel>();
        services.AddSingleton<InstancesViewModel>();
        services.AddSingleton<SettingsViewModel>();
        return services.BuildServiceProvider();
    }
}
