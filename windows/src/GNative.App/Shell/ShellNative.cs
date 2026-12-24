using System.Runtime.InteropServices;

namespace GNative.App.Shell;

/// <summary>The Win32 calls of the shell: the tray icon, window styles, keyboard characters, the clipboard sequence number.</summary>
internal static unsafe partial class ShellNative
{
    public const uint NimAdd = 0;
    public const uint NimModify = 1;
    public const uint NimDelete = 2;
    public const uint NimSetVersion = 4;

    public const uint NifMessage = 0x1;
    public const uint NifIcon = 0x2;
    public const uint NifTip = 0x4;

    public const uint NotifyIconVersion4 = 4;

    public const uint WmApp = 0x8000;
    public const uint WmContextMenu = 0x7B;
    public const uint WmLButtonUp = 0x202;
    public const uint NinSelect = 0x400;
    public const uint NinKeySelect = 0x401;

    public const int GwlExStyle = -20;
    public const int GwlStyle = -16;
    /// <summary>WS_CAPTION | WS_THICKFRAME | WS_BORDER: what is left of a frame after the presenter hides the title bar.</summary>
    public const nint WsFrame = 0x00C00000 | 0x00040000 | 0x00800000;
    /// <summary>WS_EX_DLGMODALFRAME | WS_EX_WINDOWEDGE | WS_EX_CLIENTEDGE | WS_EX_STATICEDGE: the bevels.</summary>
    public const nint WsExEdges = 0x1 | 0x100 | 0x200 | 0x20000;
    public const nint WsExToolWindow = 0x80;
    public const nint WsExNoActivate = 0x08000000;
    public const nint WsExTopmost = 0x8;

    public const uint DwmwaWindowCornerPreference = 33;
    public const int DwmwcpRound = 2;
    public const uint DwmwaBorderColor = 34;
    /// <summary>DWMWA_COLOR_NONE: no frame colour (the card draws its own border).</summary>
    public const int DwmColorNone = unchecked((int)0xFFFFFFFE);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct NotifyIconData
    {
        public uint CbSize;
        public nint Hwnd;
        public uint Id;
        public uint Flags;
        public uint CallbackMessage;
        public nint Icon;
        public fixed char Tip[128];
        public uint State;
        public uint StateMask;
        public fixed char Info[256];
        public uint Version;
        public fixed char InfoTitle[64];
        public uint InfoFlags;
        public Guid GuidItem;
        public nint BalloonIcon;
    }

    [LibraryImport("shell32.dll", EntryPoint = "Shell_NotifyIconW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ShellNotifyIcon(uint message, ref NotifyIconData data);

    [LibraryImport("shell32.dll", EntryPoint = "ExtractIconExW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint ExtractIconEx(string file, int index, nint* large, nint* small, uint count);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DestroyIcon(nint icon);

    [LibraryImport("user32.dll", EntryPoint = "RegisterWindowMessageW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint RegisterWindowMessage(string name);

    [LibraryImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetWindowSubclass(nint hwnd, nint callback, nuint id, nuint data);

    [LibraryImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool RemoveWindowSubclass(nint hwnd, nint callback, nuint id);

    [LibraryImport("comctl32.dll")]
    public static partial nint DefSubclassProc(nint hwnd, uint message, nuint wparam, nint lparam);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    public static partial nint GetWindowLongPtr(nint hwnd, int index);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    public static partial nint SetWindowLongPtr(nint hwnd, int index, nint value);

    [LibraryImport("user32.dll")]
    public static partial uint GetDpiForWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    public static partial uint GetClipboardSequenceNumber();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetKeyboardState(byte* state);

    [LibraryImport("user32.dll")]
    public static partial int ToUnicode(uint virtualKey, uint scanCode, byte* state, char* buffer, int size, uint flags);

    [LibraryImport("user32.dll")]
    public static partial uint MapVirtualKeyW(uint code, uint mapType);

    [LibraryImport("dwmapi.dll")]
    public static partial int DwmSetWindowAttribute(nint hwnd, uint attribute, ref int value, uint size);

    /// <summary>The character a key press produces with the keyboard layout and modifiers of the moment, or null for a key that types none.</summary>
    public static string? TypedCharacter(uint virtualKey)
    {
        var state = stackalloc byte[256];
        if (!GetKeyboardState(state))
        {
            return null;
        }

        var buffer = stackalloc char[8];
        var count = ToUnicode(virtualKey, MapVirtualKeyW(virtualKey, 0), state, buffer, 8, 4);
        return count == 1 && !char.IsControl(buffer[0]) ? new string(buffer, 0, 1) : null;
    }
}
