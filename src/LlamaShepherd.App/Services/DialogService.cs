using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using KD.Avalonia.Rice.Controls;
using KD.Avalonia.Rice.Dialogs;

namespace LlamaShepherd.App.Services;

public sealed class DialogService(RiceWindow owner) : IDialogService
{
    public async Task<string?> PickFolderAsync(string title, string? start)
    {
        var folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            SuggestedStartLocation = start is null ? null : await owner.StorageProvider.TryGetFolderFromPathAsync(start),
        });
        return folders.Count == 0 ? null : folders[0].TryGetLocalPath();
    }

    public async Task<bool> ConfirmAsync(string message, string confirmText)
    {
        var result = await RiceDialog.ShowAsync(new DialogOptions
        {
            Icon = DialogIcon.Warning,
            Message = message,
            Buttons =
            [
                new DialogButton(confirmText, true) { IsAccent = true, IsDefault = true },
                DialogButton.For(DialogResult.Cancel),
            ],
        }, owner);
        return result is true;
    }

    public Task OpenUrlAsync(string url) => owner.Launcher.LaunchUriAsync(new Uri(url));

    public Task CopyAsync(string text) => owner.Clipboard?.SetTextAsync(text) ?? Task.CompletedTask;
}
