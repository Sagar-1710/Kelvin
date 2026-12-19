using System.Runtime.InteropServices;
using System.Windows.Interop;
using Kelvin.Data;

namespace Kelvin.Hardware;

public sealed record KeyboardCaptureStartResult(
    bool HookInstalled,
    bool RawKeyboardRegistered,
    bool RawConsumerRegistered,
    bool RawVendorRegistered,
    string? Error);

/// <summary>
/// Captures key presses for the hotkey manager. It installs a low-level
/// keyboard hook (which can swallow a key) and a hidden Raw Input window with
/// RIDEV_INPUTSINK so it still receives input when Kelvin is hidden in the tray.
/// Raw Input also watches consumer and vendor HID collections for macro keys
/// that do not appear as normal keyboard scan codes.
/// </summary>
public sealed class KeyboardCapture : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_SYSKEYUP = 0x0105;
    private const int WM_INPUT = 0x00FF;

    private const uint RID_INPUT = 0x10000003;
    private const uint RIDEV_INPUTSINK = 0x00000100;
    private const int RIM_TYPEKEYBOARD = 1;
    private const int RIM_TYPEHID = 2;
    private const ushort RI_KEY_BREAK = 0x01;
    private const ushort RI_KEY_E0 = 0x02;
    private const uint LLKHF_EXTENDED = 0x01;
    private const uint LLKHF_INJECTED = 0x10;

    private readonly Func<CapturedKey, bool> _handler;
    private readonly HashSet<uint> _heldHookKeys = new();
    private HwndSource? _sink;
    private IntPtr _hook = IntPtr.Zero;
    private LowLevelKeyboardProc? _hookProc;
    private bool _started;
    private bool _disposed;

    public KeyboardCapture(Func<CapturedKey, bool> handler)
    {
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
    }

    public KeyboardCaptureStartResult Start()
    {
        if (_disposed)
            return new KeyboardCaptureStartResult(false, false, false, false, "disposed");
        if (_started)
            return new KeyboardCaptureStartResult(_hook != IntPtr.Zero, false, false, false, null);

        _started = true;
        string? error = null;

        bool rawKeyboard = false;
        bool rawConsumer = false;
        bool rawVendor = false;
        try
        {
            var parameters = new HwndSourceParameters("KelvinHotkeySink")
            {
                Width = 0,
                Height = 0,
                PositionX = -32000,
                PositionY = -32000,
                WindowStyle = unchecked((int)0x80000000),
                ExtendedWindowStyle = 0x00000080
            };
            _sink = new HwndSource(parameters);
            _sink.AddHook(WndProc);
            rawKeyboard = RegisterRaw(0x01, 0x06);
            rawConsumer = RegisterRaw(0x0C, 0x01);
            rawVendor = RegisterRaw(0xFF00, 0x01);
        }
        catch (Exception ex)
        {
            error = "Raw Input init failed: " + ex.Message;
        }

        try
        {
            _hookProc = HookProc;
            _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _hookProc, GetModuleHandle(null), 0);
            if (_hook == IntPtr.Zero)
            {
                int code = Marshal.GetLastWin32Error();
                error = (error is null ? string.Empty : error + " ") + $"Keyboard hook failed: {code}";
            }
        }
        catch (Exception ex)
        {
            error = (error is null ? string.Empty : error + " ") + "Keyboard hook init failed: " + ex.Message;
        }

        return new KeyboardCaptureStartResult(_hook != IntPtr.Zero, rawKeyboard, rawConsumer, rawVendor, error);
    }

    private bool RegisterRaw(ushort usagePage, ushort usage)
    {
        if (_sink is null)
            return false;

        var device = new RAWINPUTDEVICE
        {
            usUsagePage = usagePage,
            usUsage = usage,
            dwFlags = RIDEV_INPUTSINK,
            hwndTarget = _sink.Handle
        };
        return RegisterRawInputDevices(new[] { device }, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
    }

    private IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int message = wParam.ToInt32();
            bool down = message == WM_KEYDOWN || message == WM_SYSKEYDOWN;
            bool up = message == WM_KEYUP || message == WM_SYSKEYUP;
            if (down || up)
            {
                try
                {
                    KBDLLHOOKSTRUCT info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                    int virtualKey = (int)(info.vkCode & 0xFF);
                    int scanCode = (int)(info.scanCode & 0xFF);
                    bool extended = (info.flags & LLKHF_EXTENDED) != 0;
                    bool injected = (info.flags & LLKHF_INJECTED) != 0;
                    uint keyId = (uint)(scanCode | (virtualKey << 8) | (extended ? 1 << 16 : 0));
                    bool repeat = false;
                    if (down)
                        repeat = !_heldHookKeys.Add(keyId);
                    else
                        _heldHookKeys.Remove(keyId);

                    var captured = new CapturedKey(
                        HotkeySource.KeyboardHook,
                        scanCode,
                        virtualKey,
                        extended,
                        CurrentModifiers(),
                        null,
                        null,
                        down,
                        repeat,
                        injected);

                    if (_handler(captured))
                        return (IntPtr)1;
                }
                catch
                {
                    // A hook failure must never break keyboard input.
                }
            }
        }

        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WM_INPUT)
            return IntPtr.Zero;

        try
        {
            uint headerSize = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
            uint size = 0;
            GetRawInputData(lParam, RID_INPUT, IntPtr.Zero, ref size, headerSize);
            if (size == 0)
                return IntPtr.Zero;

            IntPtr buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                if (GetRawInputData(lParam, RID_INPUT, buffer, ref size, headerSize) != size)
                    return IntPtr.Zero;

                RAWINPUTHEADER header = Marshal.PtrToStructure<RAWINPUTHEADER>(buffer);
                IntPtr data = IntPtr.Add(buffer, Marshal.SizeOf<RAWINPUTHEADER>());

                if (header.dwType == RIM_TYPEKEYBOARD)
                {
                    RAWKEYBOARD keyboard = Marshal.PtrToStructure<RAWKEYBOARD>(data);
                    bool keyUp = (keyboard.Flags & RI_KEY_BREAK) != 0;
                    bool extended = (keyboard.Flags & RI_KEY_E0) != 0;
                    int virtualKey = keyboard.VKey == 0xFF ? 0 : keyboard.VKey & 0xFF;
                    var captured = new CapturedKey(
                        HotkeySource.RawInput,
                        keyboard.MakeCode & 0xFF,
                        virtualKey,
                        extended,
                        CurrentModifiers(),
                        null,
                        null,
                        !keyUp,
                        false,
                        false);
                    _handler(captured);
                }
                else if (header.dwType == RIM_TYPEHID)
                {
                    int sizeHid = Marshal.ReadInt32(data, 0);
                    int count = Marshal.ReadInt32(data, 4);
                    if (sizeHid <= 0 || count <= 0)
                        return IntPtr.Zero;

                    int available = Math.Min(sizeHid * count, 32);
                    int take = Math.Min(available, 16);
                    byte[] bytes = new byte[take];
                    Marshal.Copy(IntPtr.Add(data, 8), bytes, 0, take);

                    bool any = false;
                    foreach (byte value in bytes)
                    {
                        if (value != 0)
                        {
                            any = true;
                            break;
                        }
                    }

                    if (!any)
                        return IntPtr.Zero;

                    string signature = "HID:" + BitConverter.ToString(bytes);
                    var captured = new CapturedKey(
                        HotkeySource.RawInput,
                        0,
                        0,
                        false,
                        CurrentModifiers(),
                        signature,
                        null,
                        true,
                        false,
                        false);
                    _handler(captured);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch
        {
            // Malformed raw input must never stop the message loop.
        }

        return IntPtr.Zero;
    }

    private static HotkeyModifiers CurrentModifiers()
    {
        HotkeyModifiers modifiers = HotkeyModifiers.None;
        if (IsDown(0x11, 0xA2, 0xA3))
            modifiers |= HotkeyModifiers.Control;
        if (IsDown(0x12, 0xA4, 0xA5))
            modifiers |= HotkeyModifiers.Alt;
        if (IsDown(0x10, 0xA0, 0xA1))
            modifiers |= HotkeyModifiers.Shift;
        if ((GetAsyncKeyState(0x5B) & 0x8000) != 0 || (GetAsyncKeyState(0x5C) & 0x8000) != 0)
            modifiers |= HotkeyModifiers.Win;
        return modifiers;
    }

    private static bool IsDown(int vk, int left, int right)
    {
        return (GetAsyncKeyState(vk) & 0x8000) != 0 ||
               (GetAsyncKeyState(left) & 0x8000) != 0 ||
               (GetAsyncKeyState(right) & 0x8000) != 0;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        if (_hook != IntPtr.Zero)
        {
            try
            {
                UnhookWindowsHookEx(_hook);
            }
            catch
            {
            }

            _hook = IntPtr.Zero;
        }

        if (_sink is not null)
        {
            try
            {
                _sink.RemoveHook(WndProc);
            }
            catch
            {
            }

            try
            {
                _sink.Dispose();
            }
            catch
            {
            }

            _sink = null;
        }

        _heldHookKeys.Clear();
        _hookProc = null;
    }

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICE
    {
        public ushort usUsagePage;
        public ushort usUsage;
        public uint dwFlags;
        public IntPtr hwndTarget;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTHEADER
    {
        public uint dwType;
        public uint dwSize;
        public IntPtr hDevice;
        public IntPtr wParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWKEYBOARD
    {
        public ushort MakeCode;
        public ushort Flags;
        public ushort Reserved;
        public ushort VKey;
        public uint Message;
        public uint ExtraInformation;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices([In] RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);
}
