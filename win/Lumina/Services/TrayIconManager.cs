using System;
using System.IO;
using System.Runtime.InteropServices;
using Lumina.Core;
using Lumina.Interop;

namespace Lumina.Services;

public sealed unsafe class TrayIconManager : IDisposable
{
    public const string ActivateExistingMessageName = "Lumina_ActivateExisting";
    private const string WindowClassName = "LuminaTrayMessageWindowClass";
    private const uint MenuCmdOpenPopover = 1001;
    private const uint MenuCmdOpenSettings = 1002;
    private const uint MenuCmdExit = 1003;

    private readonly Win32Native.WndProcDelegate _wndProcDelegate;
    private readonly uint _taskbarCreatedMsg;
    private readonly uint _activateExistingMsg;
    private IntPtr _hwnd;
    private IntPtr _hIcon;
    private bool _iconAdded;
    private bool _isVisible = true;
    private bool _lastLightTaskbar;
    private bool _disposed;

    public event Action? LeftClicked;
    public event Action? OpenSettingsRequested;
    public event Action? ExitRequested;
    public event Action? SystemResumed;
    public event Action? DisplayChanged;

    public TrayIconManager()
    {
        _wndProcDelegate = WndProc;
        _taskbarCreatedMsg = Win32Native.RegisterWindowMessageW("TaskbarCreated");
        _activateExistingMsg = Win32Native.RegisterWindowMessageW(ActivateExistingMessageName);
    }

    public void Initialize(bool visible)
    {
        _isVisible = visible;
        IntPtr hInstance = Win32Native.GetModuleHandleW(null);

        fixed (char* classNamePtr = WindowClassName)
        {
            var wc = new Win32Native.WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<Win32Native.WNDCLASSEXW>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate),
                hInstance = hInstance,
                lpszClassName = classNamePtr
            };
            Win32Native.RegisterClassExW(ref wc);
        }

        _hwnd = Win32Native.CreateWindowExW(
            0,
            WindowClassName,
            "LuminaTrayHost",
            0,
            0, 0, 0, 0,
            IntPtr.Zero,
            IntPtr.Zero,
            hInstance,
            IntPtr.Zero);

        if (_hwnd == IntPtr.Zero)
        {
            ShanghaiLogger.Shared.Error($"托盘宿主窗口创建失败 (Win32={Marshal.GetLastWin32Error()})");
            return;
        }

        LoadThemeAdaptiveIcon();

        if (_isVisible)
        {
            AddTrayIcon();
        }
    }

    private void LoadThemeAdaptiveIcon()
    {
        _lastLightTaskbar = TrayIconRenderer.IsSystemLightTaskbar();
        IntPtr newIcon = TrayIconRenderer.CreateFluentDisplayTrayIcon(_lastLightTaskbar);

        if (newIcon == IntPtr.Zero)
        {
            string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
            if (File.Exists(iconPath))
            {
                newIcon = Win32Native.LoadImageW(
                    IntPtr.Zero,
                    iconPath,
                    Win32Native.IMAGE_ICON,
                    16,
                    16,
                    Win32Native.LR_LOADFROMFILE | Win32Native.LR_DEFAULTSIZE);
            }
        }

        if (newIcon == IntPtr.Zero)
        {
            newIcon = Win32Native.LoadIconW(IntPtr.Zero, new IntPtr(32512));
        }

        if (_hIcon != IntPtr.Zero && newIcon != IntPtr.Zero)
        {
            Win32Native.DestroyIcon(_hIcon);
        }

        if (newIcon != IntPtr.Zero)
        {
            _hIcon = newIcon;
        }
    }

    private void RefreshIconForThemeChange()
    {
        bool isLight = TrayIconRenderer.IsSystemLightTaskbar();
        if (isLight == _lastLightTaskbar && _hIcon != IntPtr.Zero) return;

        LoadThemeAdaptiveIcon();
        if (_hwnd != IntPtr.Zero && _iconAdded && _hIcon != IntPtr.Zero)
        {
            var nid = BuildNotifyIconData();
            nid.uFlags = Win32Native.NIF_ICON;
            nid.hIcon = _hIcon;
            Win32Native.Shell_NotifyIconW(Win32Native.NIM_MODIFY, ref nid);
        }
    }

    public void SetVisible(bool visible)
    {
        _isVisible = visible;
        if (_hwnd == IntPtr.Zero) return;

        if (visible && !_iconAdded)
        {
            AddTrayIcon();
        }
        else if (!visible && _iconAdded)
        {
            RemoveTrayIcon();
        }
    }

    private void AddTrayIcon()
    {
        if (_hwnd == IntPtr.Zero || _iconAdded) return;

        var nid = BuildNotifyIconData();
        nid.uFlags = Win32Native.NIF_MESSAGE | Win32Native.NIF_ICON | Win32Native.NIF_TIP;
        nid.uCallbackMessage = Win32Native.WM_TRAYICON;
        nid.hIcon = _hIcon;
        WriteTip(ref nid, "Lumina — 多媒体外设控制中心");

        if (Win32Native.Shell_NotifyIconW(Win32Native.NIM_ADD, ref nid))
        {
            _iconAdded = true;
            ShanghaiLogger.Shared.Info("系统托盘图标已注册。");
        }
        else if (Win32Native.FindWindowW("Shell_TrayWnd", null) == IntPtr.Zero)
        {
            ShanghaiLogger.Shared.Warning("当前桌面尚未检测到 Explorer 任务栏 (Shell_TrayWnd)，将在任务栏就绪后自动挂载托盘图标。");
        }
        else
        {
            ShanghaiLogger.Shared.Error($"系统托盘图标注册失败 (Win32={Marshal.GetLastWin32Error()})");
        }
    }

    private void RemoveTrayIcon()
    {
        if (_hwnd == IntPtr.Zero || !_iconAdded) return;
        var nid = BuildNotifyIconData();
        Win32Native.Shell_NotifyIconW(Win32Native.NIM_DELETE, ref nid);
        _iconAdded = false;
    }

    private Win32Native.NOTIFYICONDATAW BuildNotifyIconData() => new()
    {
        cbSize = (uint)Marshal.SizeOf<Win32Native.NOTIFYICONDATAW>(),
        hWnd = _hwnd,
        uID = 1
    };

    private static void WriteTip(ref Win32Native.NOTIFYICONDATAW nid, string tip)
    {
        int len = Math.Min(tip.Length, 127);
        for (int i = 0; i < len; i++)
        {
            nid.szTip[i] = tip[i];
        }
        nid.szTip[len] = '\0';
    }

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == Win32Native.WM_TRAYICON)
        {
            uint mouseMsg = (uint)(lParam.ToInt64() & 0xFFFF);
            if (mouseMsg == Win32Native.WM_LBUTTONUP)
            {
                LeftClicked?.Invoke();
            }
            else if (mouseMsg is Win32Native.WM_RBUTTONUP or Win32Native.WM_CONTEXTMENU)
            {
                ShowContextMenu();
            }
            return IntPtr.Zero;
        }

        if (msg == _taskbarCreatedMsg && _taskbarCreatedMsg != 0)
        {
            _iconAdded = false;
            if (_isVisible)
            {
                AddTrayIcon();
            }
            return IntPtr.Zero;
        }

        if (msg == _activateExistingMsg && _activateExistingMsg != 0)
        {
            LeftClicked?.Invoke();
            return IntPtr.Zero;
        }

        if (msg == Win32Native.WM_SETTINGCHANGE)
        {
            RefreshIconForThemeChange();
        }
        else if (msg == Win32Native.WM_DISPLAYCHANGE)
        {
            RefreshIconForThemeChange();
            DisplayChanged?.Invoke();
        }
        else if (msg == Win32Native.WM_POWERBROADCAST)
        {
            int evt = wParam.ToInt32();
            if (evt == Win32Native.PBT_APMRESUMEAUTOMATIC || evt == Win32Native.PBT_APMRESUMESUSPEND)
            {
                SystemResumed?.Invoke();
            }
        }

        return Win32Native.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private void ShowContextMenu()
    {
        IntPtr hMenu = Win32Native.CreatePopupMenu();
        if (hMenu == IntPtr.Zero) return;

        try
        {
            Win32Native.AppendMenuW(hMenu, Win32Native.MF_STRING, (UIntPtr)MenuCmdOpenPopover, "打开控制面板");
            Win32Native.AppendMenuW(hMenu, Win32Native.MF_STRING, (UIntPtr)MenuCmdOpenSettings, "设置...");
            Win32Native.AppendMenuW(hMenu, Win32Native.MF_SEPARATOR, UIntPtr.Zero, null);
            Win32Native.AppendMenuW(hMenu, Win32Native.MF_STRING, (UIntPtr)MenuCmdExit, "退出 Lumina");

            Win32Native.GetCursorPos(out var pt);
            Win32Native.SetForegroundWindow(_hwnd);
            int cmd = Win32Native.TrackPopupMenuEx(
                hMenu,
                Win32Native.TPM_RIGHTBUTTON | Win32Native.TPM_RETURNCMD | Win32Native.TPM_NONOTIFY,
                pt.X,
                pt.Y,
                _hwnd,
                IntPtr.Zero);

            switch ((uint)cmd)
            {
                case MenuCmdOpenPopover:
                    LeftClicked?.Invoke();
                    break;
                case MenuCmdOpenSettings:
                    OpenSettingsRequested?.Invoke();
                    break;
                case MenuCmdExit:
                    ExitRequested?.Invoke();
                    break;
            }
        }
        finally
        {
            Win32Native.DestroyMenu(hMenu);
        }
    }

    public static void BroadcastActivateExisting()
    {
        uint msg = Win32Native.RegisterWindowMessageW(ActivateExistingMessageName);
        if (msg != 0)
        {
            // HWND_BROADCAST = 0xFFFF
            Win32Native.PostMessageW(new IntPtr(0xFFFF), msg, IntPtr.Zero, IntPtr.Zero);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        RemoveTrayIcon();

        if (_hIcon != IntPtr.Zero)
        {
            Win32Native.DestroyIcon(_hIcon);
            _hIcon = IntPtr.Zero;
        }

        if (_hwnd != IntPtr.Zero)
        {
            Win32Native.DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }

        Win32Native.UnregisterClassW(WindowClassName, Win32Native.GetModuleHandleW(null));
    }
}
