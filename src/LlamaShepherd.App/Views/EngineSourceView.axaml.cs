using Avalonia.Controls;
using Avalonia.Threading;

namespace LlamaShepherd.App.Views;

public partial class EngineSourceView : UserControl
{
    public EngineSourceView()
    {
        InitializeComponent();
        // Follow the log as long as its end is visible.
        BuildLogScroll.ScrollChanged += (_, e) =>
        {
            if (e.ExtentDelta.Y > 0 && BuildLogScroll.Offset.Y + BuildLogScroll.Viewport.Height >= BuildLogScroll.Extent.Height - e.ExtentDelta.Y - 40)
                Dispatcher.UIThread.Post(BuildLogScroll.ScrollToEnd);
        };
    }
}
