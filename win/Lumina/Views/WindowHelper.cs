using System;
using Lumina.Interop;
using Lumina.Services;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.UI;
using WinRT;
using WinRT.Interop;

namespace Lumina.Views;

internal static class WindowHelper
{
    private sealed class BackdropHolder : IDisposable
    {
        private DesktopAcrylicController? _controller;

        public BackdropHolder(DesktopAcrylicController controller)
        {
            _controller = controller;
        }

        public void Dispose()
        {
            _controller?.Dispose();
            _controller = null;
        }
    }

    public static IntPtr GetHwnd(Window window) => WindowNative.GetWindowHandle(window);

    public static AppWindow GetAppWindow(Window window)
    {
        IntPtr hwnd = GetHwnd(window);
        WindowId id = Win32Interop.GetWindowIdFromWindow(hwnd);
        return AppWindow.GetFromWindowId(id);
    }

    public static IDisposable? AttachCustomDarkAcrylic(Window window, float tintOpacity = 0.42f, float luminosityOpacity = 0.62f)
    {
        try
        {
            if (!DesktopAcrylicController.IsSupported())
            {
                return null;
            }

            var config = new SystemBackdropConfiguration
            {
                IsInputActive = true,
                Theme = SystemBackdropTheme.Dark
            };

            var controller = new DesktopAcrylicController
            {
                TintColor = Color.FromArgb(255, 16, 17, 23),
                TintOpacity = tintOpacity,
                LuminosityOpacity = luminosityOpacity,
                FallbackColor = Color.FromArgb(255, 22, 23, 29)
            };

            var target = window.As<ICompositionSupportsSystemBackdrop>();
            controller.AddSystemBackdropTarget(target);
            controller.SetSystemBackdropConfiguration(config);

            window.Closed += (_, _) => controller.Dispose();
            return new BackdropHolder(controller);
        }
        catch
        {
            return null;
        }
    }

    public static void ApplyDarkWindowChrome(Window window, bool setIcon = true)
    {
        IntPtr hwnd = GetHwnd(window);
        int dark = 1;
        Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

        int cornerPref = Win32Native.DWMWCP_ROUND;
        Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));

        if (setIcon)
        {
            var appWindow = GetAppWindow(window);
            string iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
            if (System.IO.File.Exists(iconPath))
            {
                appWindow.SetIcon(iconPath);
            }
        }
    }

    public static void ConfigureBorderlessToolWindow(Window window, bool clickThroughOverlay = false)
    {
        IntPtr hwnd = GetHwnd(window);
        var appWindow = GetAppWindow(window);

        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
            presenter.IsAlwaysOnTop = true;
        }

        try
        {
            appWindow.IsShownInSwitchers = false;
        }
        catch
        {
            // Fallback handled below via WS_EX_TOOLWINDOW
        }

        ApplyDarkWindowChrome(window, setIcon: false);

        long style = Win32Native.GetWindowLongPtr(hwnd, Win32Native.GWL_STYLE).ToInt64();
        style &= ~(long)(Win32Native.WS_CAPTION | Win32Native.WS_THICKFRAME);
        Win32Native.SetWindowLongPtr(hwnd, Win32Native.GWL_STYLE, new IntPtr(style));

        long exStyle = Win32Native.GetWindowLongPtr(hwnd, Win32Native.GWL_EXSTYLE).ToInt64();
        exStyle |= Win32Native.WS_EX_TOOLWINDOW;
        if (clickThroughOverlay)
        {
            exStyle |= Win32Native.WS_EX_NOACTIVATE | Win32Native.WS_EX_TRANSPARENT;
        }
        Win32Native.SetWindowLongPtr(hwnd, Win32Native.GWL_EXSTYLE, new IntPtr(exStyle));

        Win32Native.SetWindowPos(
            hwnd,
            Win32Native.HWND_TOPMOST,
            0, 0, 0, 0,
            Win32Native.SWP_NOMOVE | Win32Native.SWP_NOSIZE | Win32Native.SWP_NOACTIVATE | Win32Native.SWP_FRAMECHANGED);
    }

    public static void MoveAndResizePhysical(Window window, int x, int y, int widthPx, int heightPx, bool activate)
    {
        IntPtr hwnd = GetHwnd(window);
        uint flags = Win32Native.SWP_SHOWWINDOW | (activate ? 0 : Win32Native.SWP_NOACTIVATE);
        if (!activate)
        {
            Win32Native.ShowWindow(hwnd, Win32Native.SW_SHOWNOACTIVATE);
        }
        Win32Native.SetWindowPos(hwnd, Win32Native.HWND_TOPMOST, x, y, widthPx, heightPx, flags);
        if (activate)
        {
            Win32Native.SetForegroundWindow(hwnd);
        }
    }

    public static void HideWindow(Window window)
    {
        IntPtr hwnd = GetHwnd(window);
        Win32Native.ShowWindow(hwnd, Win32Native.SW_HIDE);
    }

    public static ScreenInfo GetPrimaryOrCursorScreen() => ScreenLocator.CurrentScreenInfo();
}
