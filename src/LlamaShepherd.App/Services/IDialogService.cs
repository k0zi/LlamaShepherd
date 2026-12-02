namespace LlamaShepherd.App.Services;

public interface IDialogService
{
    /// <summary>Asks for a directory; <c>null</c> when cancelled.</summary>
    Task<string?> PickFolderAsync(string title, string? start);

    Task<bool> ConfirmAsync(string message, string confirmText);

    /// <summary>Opens a web page in the default browser.</summary>
    Task OpenUrlAsync(string url);

    Task CopyAsync(string text);
}
