using Avalonia.Controls;
using Avalonia.Threading;

namespace LlamaShepherd.App.Views;

public partial class InstancesView : UserControl
{
    public InstancesView()
    {
        InitializeComponent();
        // Follow the log as long as its end is visible.
        LogScroll.ScrollChanged += (_, e) =>
        {
            if (e.ExtentDelta.Y > 0 && LogScroll.Offset.Y + LogScroll.Viewport.Height >= LogScroll.Extent.Height - e.ExtentDelta.Y - 40)
                Dispatcher.UIThread.Post(LogScroll.ScrollToEnd);
        };
    }
}
