using System;
using Lumina.Core;
using Lumina.Models;
using Lumina.Services;
using Lumina.ViewModels;
using Lumina.Views;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Lumina;

public partial class App : Application
{
    public static bool IsShuttingDown { get; private set; }

    private DisplayViewModel? _viewModel;
    private TrayIconManager? _trayIconManager;
    private PopoverWindow? _popoverWindow;
    private HudWindow? _hudWindow;
    private SettingsWindow? _settingsWindow;

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        ShanghaiLogger.Shared.Info($"Lumina Windows 启动 ({GitBuildInfo.FullVersion})...");

        var uiQueue = DispatcherQueue.GetForCurrentThread();
        _viewModel = new DisplayViewModel(uiQueue);
        _hudWindow = new HudWindow();
        _popoverWindow = new PopoverWindow(_viewModel, OpenSettingsWindow);
        _settingsWindow = new SettingsWindow(_viewModel, PreviewHud);

        _viewModel.HudRequested += (val, screenIdx, type) =>
        {
            _hudWindow?.ShowHud(val, screenIdx, type);
        };
        _viewModel.InputHudRequested += (targetName, targetVcp, screenIdx) =>
        {
            _hudWindow?.ShowInputSwitchHud(targetName, targetVcp, screenIdx);
        };

        _trayIconManager = new TrayIconManager();
        _trayIconManager.LeftClicked += () => uiQueue.TryEnqueue(TogglePopoverWindow);
        _trayIconManager.OpenSettingsRequested += () => uiQueue.TryEnqueue(OpenSettingsWindow);
        _trayIconManager.ExitRequested += () => uiQueue.TryEnqueue(ShutdownApp);
        _trayIconManager.DisplayChanged += () => _viewModel?.RefreshDisplays();
        _trayIconManager.SystemResumed += () =>
        {
            if (SettingsModel.Shared.VolumeControlTarget == 3)
            {
                CaryAudioController.Shared.HandleSystemWake();
            }
            _viewModel?.RefreshDisplays();
        };

        SettingsModel.Shared.TrayIconVisibilityChanged += visible =>
        {
            uiQueue.TryEnqueue(() => _trayIconManager?.SetVisible(visible));
        };

        _trayIconManager.Initialize(SettingsModel.Shared.ShowTrayIcon);
        _viewModel.Initialize();

        bool silentStart = false;
        foreach (var cmdArg in Environment.GetCommandLineArgs())
        {
            if (string.Equals(cmdArg, "--autostart", StringComparison.OrdinalIgnoreCase)
                || string.Equals(cmdArg, "--silent", StringComparison.OrdinalIgnoreCase))
            {
                silentStart = true;
                break;
            }
        }

        if (!silentStart)
        {
            uiQueue.TryEnqueue(() => _popoverWindow?.ShowNearTray());
        }

        ShanghaiLogger.Shared.Info("所有子系统初始化完毕，Lumina 已驻留系统托盘。");
    }

    private void TogglePopoverWindow()
    {
        if (_popoverWindow == null) return;
        _popoverWindow.ToggleNearTray();
    }

    private void OpenSettingsWindow()
    {
        _popoverWindow?.HidePopup();
        _settingsWindow?.ShowAndActivate();
    }

    private void PreviewHud()
    {
        int screenIdx = ScreenLocator.CurrentDisplayIndex();
        int val = _viewModel?.CurrentBrightness ?? 65;
        _hudWindow?.ShowHud(val, screenIdx, HudType.Brightness);
    }

    public void ShutdownApp()
    {
        if (IsShuttingDown) return;
        IsShuttingDown = true;

        ShanghaiLogger.Shared.Info("Lumina 正在退出，释放底层钩子与托盘资源...");
        _trayIconManager?.Dispose();
        _viewModel?.Dispose();

        try { _hudWindow?.Close(); } catch { }
        try { _popoverWindow?.Close(); } catch { }
        try { _settingsWindow?.Close(); } catch { }

        Exit();
    }

    private static void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        ShanghaiLogger.Shared.Error($"未捕获 UI 异常: {e.Message}\n{e.Exception}");
        e.Handled = true;
    }
}
