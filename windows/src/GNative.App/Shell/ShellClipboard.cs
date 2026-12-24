using GNative.Desktop.Shell;
using Microsoft.UI.Dispatching;
using Windows.ApplicationModel.DataTransfer;

namespace GNative.App.Shell;

/// <summary>
/// The Windows clipboard for sign-in codes: kept out of the clipboard history (Win+V) and out of the cloud sync, because a code is a
/// secret. The sequence number tells "nothing else was copied" without reading what is on the clipboard.
/// </summary>
internal sealed class ShellClipboard(DispatcherQueue dispatcher) : IClipboardPort
{
    public long ChangeCount => ShellNative.GetClipboardSequenceNumber();

    public void SetSensitiveText(string text)
    {
        var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
        package.SetText(text);
        var options = new ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false };
        _ = Clipboard.SetContentWithOptions(package, options);
        Clipboard.Flush();
    }

    /// <summary>Runs from the timer, off the UI thread: the clipboard wants the UI thread.</summary>
    public void Clear() => _ = dispatcher.TryEnqueue(Clipboard.Clear);
}
