using System;
using System.Threading;
using System.Threading.Tasks;
using Lumina.Core;
using Lumina.Interop;

namespace Lumina.Services;

public sealed unsafe class NativeOsdSuppressor : IDisposable
{
    private readonly uint _ownPid = Win32Native.GetCurrentProcessId();
    private readonly Win32Native.WinEventDelegate _winEventDelegate;
    private readonly Win32Native.EnumWindowsProc _enumProc;
    private IntPtr _winEventHook = IntPtr.Zero;
    private long _suppressUntilTick;
    private bool _disposed;

    public NativeOsdSuppressor()
    {
        _winEventDelegate = OnWinEvent;
        _enumProc = (hWnd, _) =>
        {
            TrySuppressWindow(hWnd);
            return true;
        };
    }

    public bool IsActive => _winEventHook != IntPtr.Zero;

    public bool Start()
    {
        if (_disposed) return false;
        if (_winEventHook != IntPtr.Zero) return true;

        _winEventHook = Win32Native.SetWinEventHook(
            Win32Native.EVENT_OBJECT_CREATE,
            Win32Native.EVENT_OBJECT_LOCATIONCHANGE,
            IntPtr.Zero,
            _winEventDelegate,
            0,
            0,
            Win32Native.WINEVENT_OUTOFCONTEXT | Win32Native.WINEVENT_SKIPOWNPROCESS);

        if (_winEventHook == IntPtr.Zero)
        {
            ShanghaiLogger.Shared.Warning("Win32 原生 OSD 抑制钩子 (SetWinEventHook) 启动失败。");
            return false;
        }

        ShanghaiLogger.Shared.Info("Win32 原生 OSD 抑制钩子 (SetWinEventHook) 已就绪。");
        return true;
    }

    public void Stop()
    {
        Volatile.Write(ref _suppressUntilTick, 0);
        if (_winEventHook != IntPtr.Zero)
        {
            Win32Native.UnhookWinEvent(_winEventHook);
            _winEventHook = IntPtr.Zero;
            ShanghaiLogger.Shared.Info("Win32 原生 OSD 抑制钩子已卸载。");
        }
    }

    public void SuppressBriefly(int durationMs = 1600)
    {
        if (_disposed || durationMs <= 0) return;

        Volatile.Write(ref _suppressUntilTick, Environment.TickCount64 + durationMs);
        SweepMatchingOsdWindows();

        _ = Task.Delay(14).ContinueWith(_ => SweepMatchingOsdWindows(), TaskScheduler.Default);
        _ = Task.Delay(42).ContinueWith(_ => SweepMatchingOsdWindows(), TaskScheduler.Default);
    }

    public static bool IsCandidateOsdDimensions(bool isModernXamlIsland, int width, int height)
    {
        if (width is < 48 or > 920 || height is < 24 or > 380)
        {
            return false;
        }
        if (isModernXamlIsland && width < height)
        {
            return false;
        }
        return true;
    }

    private void OnWinEvent(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (_disposed || Environment.TickCount64 > Volatile.Read(ref _suppressUntilTick))
        {
            return;
        }

        if (hwnd == IntPtr.Zero || idObject != 0)
        {
            return;
        }

        try
        {
            TrySuppressWindow(hwnd);
        }
        catch
        {
            // Never allow exceptions across native WinEvent callback boundary
        }
    }

    private void SweepMatchingOsdWindows()
    {
        if (_disposed || Environment.TickCount64 > Volatile.Read(ref _suppressUntilTick))
        {
            return;
        }

        try
        {
            Win32Native.EnumWindows(_enumProc, IntPtr.Zero);
        }
        catch
        {
            // Ignore transient enumeration errors
        }
    }

    private void TrySuppressWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;

        Win32Native.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0 || pid == _ownPid) return;

        char* clsBuf = stackalloc char[128];
        int len = Win32Native.GetClassNameW(hwnd, clsBuf, 128);
        if (len <= 0) return;

        var cls = new ReadOnlySpan<char>(clsBuf, len);
        bool isModernIsland = cls.SequenceEqual("XamlExplorerHostIslandWindow".AsSpan());
        bool isLegacyHost = !isModernIsland && cls.SequenceEqual("NativeHWNDHost".AsSpan());
        if (!isModernIsland && !isLegacyHost) return;

        long style = Win32Native.GetWindowLongPtr(hwnd, Win32Native.GWL_STYLE).ToInt64();
        if ((style & Win32Native.WS_CHILD) != 0 || (style & Win32Native.WS_CAPTION) != 0)
        {
            return;
        }

        if (isModernIsland)
        {
            if (Win32Native.FindWindowExW(hwnd, IntPtr.Zero, "Windows.UI.Composition.DesktopWindowContentBridge", null) == IntPtr.Zero)
            {
                return;
            }
        }
        else
        {
            if (Win32Native.FindWindowExW(hwnd, IntPtr.Zero, "DirectUIHWND", null) == IntPtr.Zero)
            {
                return;
            }
        }

        if (!Win32Native.GetWindowRect(hwnd, out var rc)) return;

        if (rc.Left <= -20000 && rc.Top <= -20000)
        {
            if (Win32Native.IsWindowVisible(hwnd))
            {
                Win32Native.ShowWindowAsync(hwnd, Win32Native.SW_HIDE);
            }
            return;
        }

        if (!IsCandidateOsdDimensions(isModernIsland, rc.Width, rc.Height))
        {
            return;
        }

        Win32Native.SetWindowPos(
            hwnd,
            IntPtr.Zero,
            -32000,
            -32000,
            0,
            0,
            Win32Native.SWP_NOSIZE
            | Win32Native.SWP_NOZORDER
            | Win32Native.SWP_NOOWNERZORDER
            | Win32Native.SWP_NOACTIVATE
            | Win32Native.SWP_ASYNCWINDOWPOS);

        Win32Native.ShowWindowAsync(hwnd, Win32Native.SW_HIDE);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
