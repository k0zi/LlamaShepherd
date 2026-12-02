using Avalonia.Data.Converters;

namespace LlamaShepherd.App.Controls;

/// <summary>Hides without changing the layout.</summary>
public static class BoolToOpacity
{
    public static FuncValueConverter<bool, double> Instance { get; } = new(visible => visible ? 1 : 0);
}
