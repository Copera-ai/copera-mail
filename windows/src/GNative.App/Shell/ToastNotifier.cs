using System.Security.Cryptography;
using System.Text;
using GNative.Desktop.Shell;
using Microsoft.Windows.AppNotifications;

namespace GNative.App.Shell;

/// <summary>
/// Mail notifications with actions (UNUserNotificationCenter on the Mac) through the Windows App SDK. Windows asks no permission;
/// the user's Focus assist and per-app settings decide what shows. Clicks and button presses arrive in <see cref="Activated"/> with
/// the text the toast carried (<see cref="NotificationArguments"/>), on whichever thread Windows picks.
/// </summary>
internal sealed class ToastNotifier : INotificationCenter, IDisposable
{
    private bool _registered;

    public event Action<string>? Activated;

    public Task<bool> PrepareAsync()
    {
        if (_registered)
        {
            return Task.FromResult(true);
        }

        try
        {
            AppNotificationManager.Default.NotificationInvoked += OnInvoked;
            AppNotificationManager.Default.Register();
            _registered = true;
        }
        catch (Exception exception) when (exception is System.Runtime.InteropServices.COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            return Task.FromResult(false);
        }

        return Task.FromResult(true);
    }

    public async Task PostAsync(MailNotification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);
        if (!await PrepareAsync())
        {
            return;
        }

        var toast = new AppNotification(ToastXml.Build(notification))
        {
            Tag = Short(notification.Id),
            // One stack per account, so two accounts never merge into one.
            Group = Short(notification.Payload.Account.Value),
        };
        AppNotificationManager.Default.Show(toast);
    }

    public async Task RemoveAsync(IReadOnlyList<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (!_registered)
        {
            return;
        }

        foreach (var id in ids)
        {
            await AppNotificationManager.Default.RemoveByTagAsync(Short(id));
        }
    }

    public void Dispose()
    {
        if (!_registered)
        {
            return;
        }

        AppNotificationManager.Default.NotificationInvoked -= OnInvoked;
        _registered = false;
    }

    /// <summary>Removes what <see cref="PrepareAsync"/> registered for this user (the uninstall hook and the test clean-up call it).</summary>
    public static void Unregister()
    {
        try
        {
            AppNotificationManager.Default.Unregister();
        }
        catch (Exception exception) when (exception is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            // Nothing was registered.
        }
    }

    /// <summary>Tags and groups hold 64 characters at most; a hash keeps any id within that.</summary>
    private static string Short(string id) =>
        id.Length <= 48 ? id : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..32];

    private void OnInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args) => Activated?.Invoke(args.Argument);
}
