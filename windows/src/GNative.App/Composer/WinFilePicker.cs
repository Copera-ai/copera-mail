using GNative.Desktop.Composer;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace GNative.App.Composer;

/// <summary>The system file dialogs for attachments and inline images.</summary>
internal sealed class WinFilePicker(Func<nint> window) : IFilePicker
{
    public async Task<IReadOnlyList<string>> PickFilesAsync()
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, window());
        var files = await picker.PickMultipleFilesAsync();
        return [.. files.Select(file => file.Path)];
    }

    public async Task<string?> PickImageAsync()
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
        foreach (var extension in new[] { ".png", ".jpg", ".jpeg", ".gif" })
        {
            picker.FileTypeFilter.Add(extension);
        }

        InitializeWithWindow.Initialize(picker, window());
        return (await picker.PickSingleFileAsync())?.Path;
    }
}
