using System;
using System.ComponentModel;
using System.Linq;
using System.Text.RegularExpressions;
using Lumina.Models;
using Lumina.Services;
using Lumina.ViewModels;
using Lumina.Views.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI;

namespace Lumina.Views;

public sealed partial class PopoverWindow : Window
{
    private const int WidthDip = 336;
    private const int HeightDip = 358;

    private readonly DisplayViewModel _viewModel;
    private readonly Action _openSettings;
    private readonly IDisposable? _backdropHolder;
    private bool _isShown;

    public PopoverWindow(DisplayViewModel viewModel, Action openSettings)
    {
        _viewModel = viewModel;
        _openSettings = openSettings;

        InitializeComponent();

        _backdropHolder = WindowHelper.AttachCustomDarkAcrylic(this, tintOpacity: 0.56f, luminosityOpacity: 0.72f);
        WindowHelper.ConfigureBorderlessToolWindow(this, clickThroughOverlay: false);
        WindowHelper.HideWindow(this);

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        SettingsModel.Shared.PropertyChanged += OnSettingsPropertyChanged;
        Activated += OnWindowActivated;

        if (Content is FrameworkElement root)
        {
            root.KeyDown += (_, e) =>
            {
                if (e.Key == VirtualKey.Escape)
                {
                    HidePopup();
                }
            };
        }

        SyncAllUi();
    }

    public void ToggleNearTray()
    {
        if (_isShown)
        {
            HidePopup();
        }
        else
        {
            ShowNearTray();
        }
    }

    public void ShowNearTray()
    {
        var screen = ScreenLocator.CurrentScreenInfo();
        _viewModel.ActiveDisplayId = screen.Index;
        _viewModel.RefreshDisplays();
        SyncAllUi();
        double scale = screen.DpiScale > 0 ? screen.DpiScale : 1.0;
        int wPx = (int)Math.Round(WidthDip * scale);
        int hPx = (int)Math.Round(HeightDip * scale);
        int marginPx = (int)Math.Round(12 * scale);

        int x = screen.WorkLeft + screen.WorkWidth - wPx - marginPx;
        int y = screen.WorkTop + screen.WorkHeight - hPx - marginPx;

        if (x < screen.WorkLeft) x = screen.WorkLeft + marginPx;
        if (y < screen.WorkTop) y = screen.WorkTop + marginPx;

        _isShown = true;
        WindowHelper.MoveAndResizePhysical(this, x, y, wPx, hPx, activate: true);
        Activate();
    }

    public void HidePopup()
    {
        if (!_isShown) return;
        _isShown = false;
        WindowHelper.HideWindow(this);
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated && _isShown)
        {
            HidePopup();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        DispatcherQueue.TryEnqueue(SyncAllUi);
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        DispatcherQueue.TryEnqueue(SyncAllUi);
    }

    private void SyncAllUi()
    {
        var activeDisplay = _viewModel.Displays.FirstOrDefault(d => d.Id == _viewModel.ActiveDisplayId);
        string cleanDisplayName = activeDisplay?.Name?.Replace(" [主屏幕]", "") ?? _viewModel.ActiveDisplayName;
        SubtitleText.Text = string.IsNullOrWhiteSpace(cleanDisplayName)
            ? "多媒体外设控制中心"
            : $"多媒体外设控制中心 • {cleanDisplayName}";

        int brightness = _viewModel.CurrentBrightness;
        BrightnessValueText.Text = brightness.ToString();
        BrightnessSlider.Value = brightness;

        int volume = _viewModel.TargetAudioVolume;
        VolumeValueText.Text = volume.ToString();
        VolumeSlider.Value = volume;
        VolumeHeaderIcon.Kind = volume <= 0 ? SfIconKind.SpeakerMuteFill
            : volume <= 33 ? SfIconKind.SpeakerWave1Fill
            : volume <= 66 ? SfIconKind.SpeakerWave2Fill
            : SfIconKind.SpeakerWave3Fill;

        string targetLabel = SettingsModel.Shared.VolumeControlTarget switch
        {
            1 => "系统硬件",
            2 => "双屏联动",
            3 => "Cary Audio",
            _ => "外接显示器"
        };
        var audioDev = AudioOutputManager.Shared.CurrentOutputDevice;
        AudioDeviceNameText.Text = audioDev != null
            ? $"{targetLabel} · {FormatDeviceDisplayName(audioDev.Name)}"
            : targetLabel;
        ToolTipService.SetToolTip(AudioDeviceButton, audioDev != null
            ? $"当前输出: {audioDev.Name} ({audioDev.TransportDescription})\n点击切换 Windows 默认音频输出设备"
            : "点击切换 Windows 默认音频输出设备");

        bool sync = SettingsModel.Shared.SyncAllDisplaysBrightness;
        SyncLabel.Text = sync ? "双屏同步" : "单屏控制";
        SyncIcon.Kind = sync ? SfIconKind.Link : SfIconKind.Display;

        var accentBrush = new SolidColorBrush(Color.FromArgb(255, 245, 184, 46));
        var mutedBrush = new SolidColorBrush(Color.FromArgb(165, 255, 255, 255));
        SyncIcon.IconForeground = sync ? accentBrush : mutedBrush;
        SyncLabel.Foreground = sync ? accentBrush : mutedBrush;
        SyncToggleButton.Background = sync
            ? new SolidColorBrush(Color.FromArgb(38, 245, 184, 46))
            : new SolidColorBrush(Color.FromArgb(18, 255, 255, 255));
        SyncToggleButton.BorderBrush = sync
            ? new SolidColorBrush(Color.FromArgb(72, 245, 184, 46))
            : new SolidColorBrush(Color.FromArgb(18, 255, 255, 255));
    }

    private static string FormatDeviceDisplayName(string rawName)
    {
        string cleaned = Regex.Replace(rawName.Trim(), @"^\d+\s*-\s*", "");
        int parenIdx = cleaned.IndexOf('(');
        if (parenIdx > 2)
        {
            cleaned = cleaned[..parenIdx].Trim();
        }
        return string.IsNullOrWhiteSpace(cleaned) ? rawName : cleaned;
    }

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e) => _openSettings();

    private void OnToggleSyncClick(object sender, RoutedEventArgs e)
    {
        SettingsModel.Shared.SyncAllDisplaysBrightness = !SettingsModel.Shared.SyncAllDisplaysBrightness;
    }

    private void OnDecreaseBrightnessClick(object sender, RoutedEventArgs e)
        => _viewModel.DecreaseBrightness(_viewModel.ActiveDisplayId);

    private void OnIncreaseBrightnessClick(object sender, RoutedEventArgs e)
        => _viewModel.IncreaseBrightness(_viewModel.ActiveDisplayId);

    private void OnBrightnessSliderChanged(object? sender, double newValue)
    {
        int rounded = ((int)Math.Round(newValue / 5.0)) * 5;
        _viewModel.SetBrightness(rounded, _viewModel.ActiveDisplayId);
    }

    private void OnDecreaseVolumeClick(object sender, RoutedEventArgs e)
        => _viewModel.DecreaseVolume(_viewModel.ActiveDisplayId);

    private void OnIncreaseVolumeClick(object sender, RoutedEventArgs e)
        => _viewModel.IncreaseVolume(_viewModel.ActiveDisplayId);

    private void OnToggleMuteClick(object sender, RoutedEventArgs e)
        => _viewModel.ToggleMute(_viewModel.ActiveDisplayId);

    private void OnVolumeSliderChanged(object? sender, double newValue)
    {
        int rounded = ((int)Math.Round(newValue / 5.0)) * 5;
        _viewModel.SetVolume(rounded, _viewModel.ActiveDisplayId);
    }

    private void OnAudioDeviceButtonClick(object sender, RoutedEventArgs e)
    {
        var flyout = new MenuFlyout();
        var devices = AudioOutputManager.Shared.OutputDevices;
        var current = AudioOutputManager.Shared.CurrentOutputDevice;

        foreach (var dev in devices)
        {
            var item = new ToggleMenuFlyoutItem
            {
                Text = $"{dev.Name} ({dev.TransportDescription})",
                IsChecked = current?.Id == dev.Id
            };
            string devId = dev.Id;
            item.Click += (_, _) => AudioOutputManager.Shared.SetDefaultOutputDevice(devId);
            flyout.Items.Add(item);
        }

        if (devices.Count > 0)
        {
            flyout.Items.Add(new MenuFlyoutSeparator());
        }

        var autoItem = new ToggleMenuFlyoutItem
        {
            Text = "自动跟随音频输出切换",
            IsChecked = SettingsModel.Shared.AutoDetectAudioOutput
        };
        autoItem.Click += (_, _) =>
        {
            SettingsModel.Shared.AutoDetectAudioOutput = !SettingsModel.Shared.AutoDetectAudioOutput;
        };
        flyout.Items.Add(autoItem);

        flyout.ShowAt(AudioDeviceButton);
    }
}
