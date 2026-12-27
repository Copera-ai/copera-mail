using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;

namespace GNative.App.Shell;

/// <summary>
/// The notification-area icon. The window that owns it is the main window (its procedure is subclassed): the icon's messages and the
/// "taskbar was recreated" broadcast (Explorer restarted) arrive there. Left click or Enter on it raises <see cref="Selected"/>,
/// right click raises <see cref="ContextRequested"/>; both carry the click point in screen pixels.
/// </summary>
internal sealed unsafe class TrayIcon : IDisposable
{
    private const uint IconId = 1;
    private const nuint SubclassId = 0x474E; // "GN"

    private static readonly uint CallbackMessage = ShellNative.WmApp + 1;
    private static readonly Dictionary<nint, TrayIcon> Instances = [];

    private readonly nint _hwnd;
    private readonly uint _taskbarCreated;
    private nint _icon;
    private string _toolTip = "Copera Mail";
    private bool _visible;
    private bool _subclassed;

    public TrayIcon(nint hwnd)
    {
        _hwnd = hwnd;
        _taskbarCreated = ShellNative.RegisterWindowMessage("TaskbarCreated");
    }

    public event Action<int, int>? Selected;

    public event Action<int, int>? ContextRequested;

    public bool IsVisible => _visible;

    public void SetVisible(bool visible)
    {
        if (visible == _visible)
        {
            return;
        }

        if (visible)
        {
            Hook();
            _icon = LoadAppIcon();
            _visible = Notify(ShellNative.NimAdd);
            if (_visible)
            {
                _ = Notify(ShellNative.NimSetVersion);
            }
        }
        else
        {
            _ = Notify(ShellNative.NimDelete);
            _visible = false;
        }
    }

    public void SetToolTip(string text)
    {
        _toolTip = text;
        if (_visible)
        {
            _ = Notify(ShellNative.NimModify);
        }
    }

    public void Dispose()
    {
        SetVisible(false);
        if (_subclassed)
        {
            ShellNative.RemoveWindowSubclass(_hwnd, (nint)(delegate* unmanaged<nint, uint, nuint, nint, nuint, nuint, nint>)&Procedure, SubclassId);
            _ = Instances.Remove(_hwnd);
            _subclassed = false;
        }

        if (_icon != 0)
        {
            ShellNative.DestroyIcon(_icon);
            _icon = 0;
        }
    }

    private void Hook()
    {
        if (_subclassed)
        {
            return;
        }

        Instances[_hwnd] = this;
        _subclassed = ShellNative.SetWindowSubclass(_hwnd, (nint)(delegate* unmanaged<nint, uint, nuint, nint, nuint, nuint, nint>)&Procedure, SubclassId, 0);
    }

    private bool Notify(uint message)
    {
        var data = new ShellNative.NotifyIconData
        {
            CbSize = (uint)Unsafe.SizeOf<ShellNative.NotifyIconData>(),
            Hwnd = _hwnd,
            Id = IconId,
            Flags = ShellNative.NifMessage | ShellNative.NifIcon | ShellNative.NifTip,
            CallbackMessage = CallbackMessage,
            Icon = _icon,
            Version = ShellNative.NotifyIconVersion4,
        };
        var tip = _toolTip.Length > 127 ? _toolTip[..127] : _toolTip;
        for (var index = 0; index < tip.Length; index++)
        {
            data.Tip[index] = tip[index];
        }

        return ShellNative.ShellNotifyIcon(message, ref data);
    }

    private static nint LoadAppIcon()
    {
        var path = Environment.ProcessPath;
        if (path is null)
        {
            return 0;
        }

        nint small = 0;
        return ShellNative.ExtractIconEx(path, 0, null, &small, 1) > 0 ? small : 0;
    }

    [UnmanagedCallersOnly]
    private static nint Procedure(nint hwnd, uint message, nuint wparam, nint lparam, nuint id, nuint data)
    {
        if (Instances.TryGetValue(hwnd, out var tray))
        {
            if (message == CallbackMessage)
            {
                // Version 4: the low word of lparam is the event, wparam holds the anchor point (screen pixels).
                var eventId = (uint)(lparam & 0xFFFF);
                var x = (short)(wparam & 0xFFFF);
                var y = (short)((wparam >> 16) & 0xFFFF);
                if (eventId is ShellNative.NinSelect or ShellNative.NinKeySelect or ShellNative.WmLButtonUp)
                {
                    tray.Selected?.Invoke(x, y);
                }
                else if (eventId == ShellNative.WmContextMenu)
                {
                    tray.ContextRequested?.Invoke(x, y);
                }

                return 0;
            }

            if (message == tray._taskbarCreated && tray._visible)
            {
                // Explorer restarted: the icon is gone and has to be added again.
                _ = tray.Notify(ShellNative.NimAdd);
                _ = tray.Notify(ShellNative.NimSetVersion);
            }
        }

        return ShellNative.DefSubclassProc(hwnd, message, wparam, lparam);
    }
}
