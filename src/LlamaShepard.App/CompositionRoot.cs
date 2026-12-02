using KD.Avalonia.Rice.Controls;
using LlamaShepard.App.Services;
using LlamaShepard.App.ViewModels;
using LlamaShepard.Core.Devices;
using LlamaShepard.Core.Estimation;
using LlamaShepard.Core.Launch;
using LlamaShepard.Core.Runtime;
using LlamaShepard.Core.Source;
using Microsoft.Extensions.DependencyInjection;

namespace LlamaShepard.App;

internal static class CompositionRoot
{
    public static ServiceProvider Build(RiceWindow mainWindow)
    {
        var services = new ServiceCollection();
        services.AddSingleton(Program.Settings);
        services.AddSingleton<BuildGate>();
        services.AddSingleton<IToolRunner>(sp => new ToolRunner(sp.GetRequiredService<BuildGate>()));
        services.AddSingleton<ICommandRunner, CommandRunner>();
        services.AddSingleton(sp => new LlamaSource(sp.GetRequiredService<IToolRunner>(),
            sp.GetRequiredService<ICommandRunner>(), sp.GetRequiredService<BuildGate>()));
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
        services.AddSingleton<LlamaSourceViewModel>();
        services.AddSingleton<SettingsViewModel>();
        return services.BuildServiceProvider();
    }
}
