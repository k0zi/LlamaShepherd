using CommunityToolkit.Mvvm.ComponentModel;
using LlamaShepherd.App.Resources;
using LlamaShepherd.Core.Devices;

namespace LlamaShepherd.App.ViewModels;

/// <summary>A device that can be selected.</summary>
public sealed partial class GpuItemViewModel : ObservableObject
{
    private GpuDevice _device;

    public GpuItemViewModel(GpuDevice device) => _device = device;

    public string Id => _device.Id;

    public GpuDevice Device
    {
        get => _device;
        set
        {
            if (_device == value)
                return;
            _device = value;
            OnPropertyChanged(string.Empty);
        }
    }

    /// <summary>Without the driver in brackets.</summary>
    public string Name => _device.Name.Split(" (")[0];

    public string Details
    {
        get
        {
            var parts = new List<string> { Id };
            if (_device.PciAddress is { } pci)
                parts.Add(pci);
            if (_device.IsIntegrated)
                parts.Add(Strings.SharedMemory);
            if (_device.DrivesDisplay)
                parts.Add(Strings.DrivesDisplay);
            return string.Join(" · ", parts);
        }
    }

    public string MemoryText => string.Format(Strings.FreeOfTotal, Format.GiB(_device.FreeMiB), Format.GiB(_device.TotalMiB));

    public double UsedMiB => _device.TotalMiB - _device.FreeMiB;

    public double TotalMiB => _device.TotalMiB;

    [ObservableProperty] private bool _isSelected;

    /// <summary>Proportion of a manual split.</summary>
    [ObservableProperty] private double _share = 1;

    public void RefreshTexts() => OnPropertyChanged(string.Empty);
}
