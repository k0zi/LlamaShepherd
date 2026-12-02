using Avalonia.Controls;
using KD.Avalonia.Rice.Controls;
using LlamaShepherd.App.ViewModels;

namespace LlamaShepherd.App.Views;

public partial class MainWindow : RiceWindow
{
    private bool _canClose;
    private bool _closing;

    public MainWindow()
    {
        InitializeComponent();
        SideMenu.SelectionChanged += (_, _) =>
        {
            if (ViewModel is not { } vm)
                return;
            if (SideMenu.SelectedItem == LaunchItem)
                vm.CurrentPage = vm.Launch;
            else if (SideMenu.SelectedItem == InstancesItem)
                vm.CurrentPage = vm.Instances;
            else if (SideMenu.SelectedItem == SettingsItem)
                vm.CurrentPage = vm.Settings;
        };
        Opened += async (_, _) =>
        {
            if (ViewModel is not { } vm)
                return;
            vm.Launch.Started += (_, _) =>
            {
                SideMenu.SelectedItem = InstancesItem;
                vm.Instances.SelectNewest();
            };
            await vm.InitializeAsync();
        };
    }

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_canClose || e.Cancel || ViewModel is not { } vm)
            return;
        e.Cancel = true; // until the servers are stopped
        if (_closing)
            return;
        _closing = true;
        try
        {
            _canClose = await vm.CloseAsync();
        }
        finally
        {
            _closing = false;
        }
        if (_canClose)
            Close();
    }
}
