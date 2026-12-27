using GNative.Core.Mail;
using GNative.Desktop.Services;

namespace GNative.Desktop.Reader;

/// <summary>
/// Turns "the open conversation changed" into showing it and marking it read, once. The list publishes a new row view model for the
/// open conversation whenever its data changes (marking it read does), and the view model then raises SelectedThread again with the
/// same key: that is not an opening, so nothing is reloaded and nothing is marked twice.
/// </summary>
public sealed class ConversationOpener(ConversationViewModel reader, AutoReadController? autoRead = null)
{
    private ThreadKey? _open;

    /// <summary>Call with the key of the open conversation each time the selection raises a change.</summary>
    /// <returns>True when a different conversation (or none) is open now.</returns>
    public bool Selected(ThreadKey? key)
    {
        if (key == _open)
        {
            return false;
        }

        _open = key;
        reader.Show(key);
        autoRead?.FocusChanged();
        return true;
    }
}
