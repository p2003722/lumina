using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Lumina.Core;
using Lumina.Models;
using Lumina.Services;
using Lumina.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Windows.UI;

namespace Lumina.Views;

public sealed partial class SettingsWindow : Window
{
    private readonly DisplayViewModel _viewModel;
    private readonly Action _previewHud;
    private readonly IDisposable? _backdropHolder;
    private string? _recordingActionTag;
    private bool _isLoading;

    public SettingsWindow(DisplayViewModel viewModel, Action previewHud)
    {
        _viewModel = viewModel;
        _previewHud = previewHud;

        _isLoading = true;
        InitializeComponent();
        ConfigureControlRanges();
        LoadAboutLogo();

        _backdropHolder = WindowHelper.AttachCustomDarkAcrylic(this, tintOpacity: 0.74f, luminosityOpacity: 0.84f);
        if (_backdropHolder == null)
        {
            try
            {
                SystemBackdrop = MicaController.IsSupported()
                    ? new MicaBackdrop()
                    : new DesktopAcrylicBackdrop();
            }
            catch
            {
                // Ignore backdrop init failures on older desktop hosts
            }
        }

        try
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(TitleBarRegion);
        }
        catch
        {
            // Ignore titlebar customization failures
        }

        WindowHelper.ApplyDarkWindowChrome(this, setIcon: true);

        var appWindow = WindowHelper.GetAppWindow(this);
        appWindow.Resize(new SizeInt32(660, 645));
        appWindow.Closing += OnAppWindowClosing;

        AboutVersionText.Text = $"Version {GitBuildInfo.FullVersion}";

        Activated += OnSettingsWindowActivated;
        _viewModel.KeyboardHook.KeyCaptured += OnKeyCaptured;
        AudioOutputManager.Shared.DevicesChanged += () => DispatcherQueue.TryEnqueue(PopulateAudioDevices);

        SelectTab("general");
        LoadFromSettings();
    }

    private void ConfigureControlRanges()
    {
        ThrottleDelayBox.Maximum = 1000;
        ThrottleDelayBox.Minimum = 20;

        HudDurationSlider.Maximum = 5.0;
        HudDurationSlider.Minimum = 0.5;
        HudDurationSlider.StepFrequency = 0.1;

        BrightnessMinSlider.Maximum = 50;
        BrightnessMinSlider.Minimum = 0;
        BrightnessMinSlider.StepFrequency = 5;

        BrightnessMaxSlider.Maximum = 100;
        BrightnessMaxSlider.Minimum = 50;
        BrightnessMaxSlider.StepFrequency = 5;

        InputSourceACodeBox.Maximum = 255;
        InputSourceACodeBox.Minimum = 0;

        InputSourceBCodeBox.Maximum = 255;
        InputSourceBCodeBox.Minimum = 0;

        CaryVolMinBox.Maximum = 100;
        CaryVolMinBox.Minimum = 0;

        CaryVolMaxBox.Maximum = 200;
        CaryVolMaxBox.Minimum = 1;

        InputCooldownSlider.Maximum = 3000;
        InputCooldownSlider.Minimum = 200;
        InputCooldownSlider.StepFrequency = 100;
    }

    private void LoadAboutLogo()
    {
        try
        {
            string logoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "logo.png");
            if (File.Exists(logoPath))
            {
                AboutLogoBrush.ImageSource = new BitmapImage(new Uri(logoPath));
            }
        }
        catch
        {
            // Ignore optional logo load error
        }
    }

    public void ShowAndActivate()
    {
        LoadFromSettings();
        RefreshConnectedDisplays();
        PopulateAudioDevices();
        WindowHelper.GetAppWindow(this).Show();
        Activate();
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (App.IsShuttingDown) return;
        args.Cancel = true;
        StopKeyRecording();
        sender.Hide();
    }

    private void OnTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag)
        {
            SelectTab(tag);
        }
    }

    private void OnSettingsWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated && _recordingActionTag != null)
        {
            StopKeyRecording();
        }
    }

    private void SelectTab(string tag)
    {
        if (_recordingActionTag != null)
        {
            StopKeyRecording();
        }

        GeneralTabPanel.Visibility = tag == "general" ? Visibility.Visible : Visibility.Collapsed;
        DisplayTabPanel.Visibility = tag == "display" ? Visibility.Visible : Visibility.Collapsed;
        AudioTabPanel.Visibility = tag == "audio" ? Visibility.Visible : Visibility.Collapsed;
        KeysTabPanel.Visibility = tag == "keys" ? Visibility.Visible : Visibility.Collapsed;
        AboutTabPanel.Visibility = tag == "about" ? Visibility.Visible : Visibility.Collapsed;

        StyleTabButton(TabGeneralBtn, tag == "general");
        StyleTabButton(TabDisplayBtn, tag == "display");
        StyleTabButton(TabAudioBtn, tag == "audio");
        StyleTabButton(TabKeysBtn, tag == "keys");
        StyleTabButton(TabAboutBtn, tag == "about");

        if (tag == "display") RefreshConnectedDisplays();
        if (tag == "audio") PopulateAudioDevices();
    }

    private static void StyleTabButton(Button btn, bool active)
    {
        btn.Background = active
            ? new SolidColorBrush(Color.FromArgb(46, 255, 255, 255))
            : new SolidColorBrush(Colors.Transparent);
        btn.Foreground = active
            ? new SolidColorBrush(Colors.White)
            : new SolidColorBrush(Color.FromArgb(160, 255, 255, 255));
    }

    private void LoadFromSettings()
    {
        _isLoading = true;
        try
        {
            var s = SettingsModel.Shared;

            // General
            LaunchAtLoginToggle.IsOn = s.LaunchAtLogin;
            ShowTrayIconToggle.IsOn = s.ShowTrayIcon;
            DebugModeToggle.IsOn = s.DebugMode;
            ThrottleDelayBox.Value = s.ThrottleDelay;
            ShowHudToggle.IsOn = s.ShowBrightnessHud;
            SelectComboTag(HudStyleCombo, s.HudStyle.ToString());
            SelectComboTag(HudPositionCombo, s.HudPosition.ToString());
            HudDurationSlider.Value = s.HudDuration;
            HudDurationLabel.Text = $"{s.HudDuration:0.1}s";

            // Display
            SelectComboTag(BrightnessStepCombo, s.BrightnessStep.ToString());
            BrightnessMinSlider.Value = s.BrightnessMin;
            BrightnessMinLabel.Text = $"{s.BrightnessMin}%";
            BrightnessMaxSlider.Value = s.BrightnessMax;
            BrightnessMaxLabel.Text = $"{s.BrightnessMax}%";
            SyncAllDisplaysToggle.IsOn = s.SyncAllDisplaysBrightness;

            SelectInputSourceRow(InputSourceACombo, InputSourceANameBox, InputSourceACodeBox, s.InputSourceA, s.InputSourceAName);
            SelectInputSourceRow(InputSourceBCombo, InputSourceBNameBox, InputSourceBCodeBox, s.InputSourceB, s.InputSourceBName);

            // Audio
            InterceptVolumeToggle.IsOn = s.InterceptVolume;
            AutoDetectAudioToggle.IsOn = s.AutoDetectAudioOutput;
            SelectComboTag(VolumeTargetCombo, s.VolumeControlTarget.ToString());
            SelectComboTag(VolumeStepCombo, s.VolumeStep.ToString());
            CaryIpBox.Text = s.CaryAudioIP;
            CaryVolMinBox.Value = s.CaryVolumeMin;
            CaryVolMaxBox.Value = s.CaryVolumeMax;
            TcpStatusCmdBox.Text = s.TcpStatusCmd;
            TcpVolUpCmdBox.Text = s.TcpVolUpCmd;
            TcpVolDownCmdBox.Text = s.TcpVolDownCmd;
            TcpMuteCmdBox.Text = s.TcpMuteCmd;
            TcpVolSetCmdBox.Text = s.TcpVolSetCmd;

            // Keys
            InterceptBrightnessToggle.IsOn = s.InterceptBrightness;
            SelectComboTag(BrightnessTargetCombo, s.BrightnessControlTarget.ToString());
            InterceptInputSwitchToggle.IsOn = s.InterceptInputSwitch;
            RefreshKeyBindingButtons();
            BrightnessVcpBox.Text = s.BrightnessVcpParam;
            InputVcpBox.Text = s.InputVcpParam;
            InputCooldownSlider.Value = s.InputSwitchCooldown;
            InputCooldownLabel.Text = $"{s.InputSwitchCooldown}ms";
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void RefreshConnectedDisplays()
    {
        ConnectedDisplaysList.Children.Clear();
        var screens = ScreenLocator.GetAllScreens();
        byte inputVcpCode = StepMath.ParseVcpCode(SettingsModel.Shared.InputVcpParam, 0x60);

        foreach (var screen in screens)
        {
            string primaryTag = screen.IsPrimary ? " [主屏]" : "";
            string typeTag = screen.IsBuiltin ? " (内建屏)" : "";
            string baseSummary = $"{screen.Index}. {screen.FriendlyName}{primaryTag} — {screen.Width}×{screen.Height}{typeTag}";

            var textBlock = new TextBlock
            {
                Text = baseSummary,
                FontFamily = new FontFamily("Segoe UI Variable Text"),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new FontIcon { Glyph = "\uE7F4", FontSize = 12, Foreground = new SolidColorBrush(Color.FromArgb(180, 255, 255, 255)) });
            row.Children.Add(textBlock);
            ConnectedDisplaysList.Children.Add(row);

            if (!screen.IsBuiltin)
            {
                IntPtr hMon = screen.HMonitor;
                Task.Run(() =>
                {
                    if (DdcCiService.TryGetInputSource(hMon, inputVcpCode, out int activeCode, out _))
                    {
                        string liveDesc = InputSourcePresets.DescribeCode(activeCode);
                        DispatcherQueue.TryEnqueue(() => textBlock.Text = $"{baseSummary}  ·  当前输入: {liveDesc}");
                    }
                });
            }
        }
    }

    private void PopulateAudioDevices()
    {
        bool prevLoading = _isLoading;
        _isLoading = true;
        try
        {
            CaryDeviceCombo.Items.Clear();
            CaryDeviceCombo.Items.Add(new ComboBoxItem { Content = "自动识别 (SMSL / Cary / AiOS)", Tag = "" });

            foreach (var dev in AudioOutputManager.Shared.OutputDevices)
            {
                CaryDeviceCombo.Items.Add(new ComboBoxItem { Content = dev.Name, Tag = dev.Name });
            }

            SelectComboTag(CaryDeviceCombo, SettingsModel.Shared.CaryAudioOutputDeviceName);
        }
        finally
        {
            _isLoading = prevLoading;
        }
    }

    private void RefreshKeyBindingButtons()
    {
        var s = SettingsModel.Shared;
        UpdateBindingButton(BindBrightnessUpBtn, "BrightnessUp", s.KeyBrightnessUp);
        UpdateBindingButton(BindBrightnessDownBtn, "BrightnessDown", s.KeyBrightnessDown);
        UpdateBindingButton(BindInputSwitchBtn, "InputSwitch", s.KeyInputSwitch);
        UpdateBindingButton(BindVolumeUpBtn, "VolumeUp", s.KeyVolumeUp);
        UpdateBindingButton(BindVolumeDownBtn, "VolumeDown", s.KeyVolumeDown);
        UpdateBindingButton(BindVolumeMuteBtn, "VolumeMute", s.KeyVolumeMute);
    }

    private void UpdateBindingButton(Button btn, string tag, KeyBinding binding)
    {
        bool recording = _recordingActionTag == tag;
        btn.Content = recording ? "按下快捷键... (Esc 清除)" : binding.ToDisplayString();
        btn.Background = recording
            ? new SolidColorBrush(Color.FromArgb(55, 255, 69, 58))
            : new SolidColorBrush(Color.FromArgb(20, 255, 255, 255));
    }

    private void OnStartKeyRecordClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;

        if (_recordingActionTag == tag)
        {
            StopKeyRecording();
            return;
        }

        _recordingActionTag = tag;
        SettingsModel.Shared.IsRecordingKey = true;
        RefreshKeyBindingButtons();
    }

    private void OnKeyCaptured(KeyBinding captured)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (string.IsNullOrEmpty(_recordingActionTag)) return;

            var s = SettingsModel.Shared;
            ShanghaiLogger.Shared.Info($"快捷键录制完成: {_recordingActionTag} → {captured.ToDisplayString()}");
            switch (_recordingActionTag)
            {
                case "BrightnessUp": s.KeyBrightnessUp = captured; break;
                case "BrightnessDown": s.KeyBrightnessDown = captured; break;
                case "InputSwitch": s.KeyInputSwitch = captured; break;
                case "VolumeUp": s.KeyVolumeUp = captured; break;
                case "VolumeDown": s.KeyVolumeDown = captured; break;
                case "VolumeMute": s.KeyVolumeMute = captured; break;
            }

            StopKeyRecording();
        });
    }

    private void StopKeyRecording()
    {
        _recordingActionTag = null;
        SettingsModel.Shared.IsRecordingKey = false;
        RefreshKeyBindingButtons();
    }

    private void OnResetKeyBindingsClick(object sender, RoutedEventArgs e)
    {
        StopKeyRecording();
        var s = SettingsModel.Shared;
        s.KeyBrightnessUp = new KeyBinding { VirtualKey = -1, HidConsumerUsage = KeyBinding.HidUsageBrightnessUp };
        s.KeyBrightnessDown = new KeyBinding { VirtualKey = -1, HidConsumerUsage = KeyBinding.HidUsageBrightnessDown };
        s.KeyInputSwitch = new KeyBinding { VirtualKey = 0x73, Ctrl = true, Alt = true };
        s.KeyVolumeUp = new KeyBinding { VirtualKey = 0xAF };
        s.KeyVolumeDown = new KeyBinding { VirtualKey = 0xAE };
        s.KeyVolumeMute = new KeyBinding { VirtualKey = 0xAD };
        RefreshKeyBindingButtons();
    }

    private static void SelectComboTag(ComboBox combo, string tag)
    {
        foreach (var obj in combo.Items)
        {
            if (obj is ComboBoxItem item && string.Equals(item.Tag?.ToString(), tag, StringComparison.Ordinal))
            {
                combo.SelectedItem = item;
                return;
            }
        }
        if (combo.Items.Count > 0) combo.SelectedIndex = 0;
    }

    private static void SelectInputSourceRow(ComboBox combo, TextBox nameBox, NumberBox codeBox, int vcpCode, string name)
    {
        string tag = InputSourcePresets.IsPresetCode(vcpCode) ? vcpCode.ToString() : "-1";
        SelectComboTag(combo, tag);
        nameBox.Text = name;
        codeBox.Value = vcpCode;
    }

    // ── Event Handlers ──

    private void OnLaunchAtLoginToggled(object sender, RoutedEventArgs e)
    {
        if (!_isLoading) SettingsModel.Shared.LaunchAtLogin = LaunchAtLoginToggle.IsOn;
    }

    private void OnShowTrayIconToggled(object sender, RoutedEventArgs e)
    {
        if (!_isLoading) SettingsModel.Shared.ShowTrayIcon = ShowTrayIconToggle.IsOn;
    }

    private void OnDebugModeToggled(object sender, RoutedEventArgs e)
    {
        if (!_isLoading) SettingsModel.Shared.DebugMode = DebugModeToggle.IsOn;
    }

    private void OnOpenLogFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = ShanghaiLogger.Shared.LogDirectory,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            ShanghaiLogger.Shared.Error($"打开日志目录失败: {ex.Message}");
        }
    }

    private void OnThrottleDelayChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_isLoading || double.IsNaN(args.NewValue)) return;
        SettingsModel.Shared.ThrottleDelay = (int)Math.Clamp(args.NewValue, 20, 1000);
    }

    private void OnShowHudToggled(object sender, RoutedEventArgs e)
    {
        if (!_isLoading) SettingsModel.Shared.ShowBrightnessHud = ShowHudToggle.IsOn;
    }

    private void OnPreviewHudClick(object sender, RoutedEventArgs e) => _previewHud();

    private void OnHudStyleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading) return;
        if (HudStyleCombo.SelectedItem is ComboBoxItem item && Enum.TryParse<HudStyle>(item.Tag?.ToString(), out var style))
        {
            SettingsModel.Shared.HudStyle = style;
        }
    }

    private void OnHudPositionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading) return;
        if (HudPositionCombo.SelectedItem is ComboBoxItem item && Enum.TryParse<HudPosition>(item.Tag?.ToString(), out var pos))
        {
            SettingsModel.Shared.HudPosition = pos;
        }
    }

    private void OnHudDurationChanged(object? sender, double newValue)
    {
        double val = Math.Round(newValue, 1);
        HudDurationLabel.Text = $"{val:0.1}s";
        if (!_isLoading) SettingsModel.Shared.HudDuration = val;
    }

    private async void OnResetDefaultsClick(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = "确认重置",
            Content = "所有设置将恢复为默认值，此操作不可撤销。",
            PrimaryButtonText = "重置",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Content.XamlRoot
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            SettingsModel.Shared.ResetToDefaults();
            LoadFromSettings();
        }
    }

    private void OnBrightnessStepChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading) return;
        if (BrightnessStepCombo.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag?.ToString(), out int step))
        {
            SettingsModel.Shared.BrightnessStep = step;
        }
    }

    private void OnBrightnessMinChanged(object? sender, double newValue)
    {
        int val = (int)Math.Round(newValue);
        BrightnessMinLabel.Text = $"{val}%";
        if (!_isLoading) SettingsModel.Shared.BrightnessMin = val;
    }

    private void OnBrightnessMaxChanged(object? sender, double newValue)
    {
        int val = (int)Math.Round(newValue);
        BrightnessMaxLabel.Text = $"{val}%";
        if (!_isLoading) SettingsModel.Shared.BrightnessMax = val;
    }

    private void OnSyncAllDisplaysToggled(object sender, RoutedEventArgs e)
    {
        if (!_isLoading) SettingsModel.Shared.SyncAllDisplaysBrightness = SyncAllDisplaysToggle.IsOn;
    }

    private void OnInputSourceAPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading) return;
        if (InputSourceACombo.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag?.ToString(), out int code) && code > 0)
        {
            string label = InputSourcePresets.GetShortName(code);
            _isLoading = true;
            InputSourceANameBox.Text = label;
            InputSourceACodeBox.Value = code;
            _isLoading = false;
            SettingsModel.Shared.InputSourceA = code;
            SettingsModel.Shared.InputSourceAName = label;
        }
    }

    private void OnInputSourceAEditChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isLoading) SettingsModel.Shared.InputSourceAName = InputSourceANameBox.Text;
    }

    private void OnInputSourceACodeChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_isLoading || double.IsNaN(args.NewValue)) return;
        SettingsModel.Shared.InputSourceA = (int)Math.Clamp(args.NewValue, 0, 255);
    }

    private void OnInputSourceBPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading) return;
        if (InputSourceBCombo.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag?.ToString(), out int code) && code > 0)
        {
            string label = InputSourcePresets.GetShortName(code);
            _isLoading = true;
            InputSourceBNameBox.Text = label;
            InputSourceBCodeBox.Value = code;
            _isLoading = false;
            SettingsModel.Shared.InputSourceB = code;
            SettingsModel.Shared.InputSourceBName = label;
        }
    }

    private void OnInputSourceBEditChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isLoading) SettingsModel.Shared.InputSourceBName = InputSourceBNameBox.Text;
    }

    private void OnInputSourceBCodeChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_isLoading || double.IsNaN(args.NewValue)) return;
        SettingsModel.Shared.InputSourceB = (int)Math.Clamp(args.NewValue, 0, 255);
    }

    private void OnTestInputSourceAClick(object sender, RoutedEventArgs e)
    {
        var s = SettingsModel.Shared;
        _viewModel.SwitchToInputExplicit(_viewModel.ActiveDisplayId, s.InputSourceA, s.InputSourceAName);
    }

    private void OnTestInputSourceBClick(object sender, RoutedEventArgs e)
    {
        var s = SettingsModel.Shared;
        _viewModel.SwitchToInputExplicit(_viewModel.ActiveDisplayId, s.InputSourceB, s.InputSourceBName);
    }

    private void OnRefreshDisplaysClick(object sender, RoutedEventArgs e)
    {
        _viewModel.RefreshDisplays();
        RefreshConnectedDisplays();
    }

    private void OnInterceptVolumeToggled(object sender, RoutedEventArgs e)
    {
        if (!_isLoading) SettingsModel.Shared.InterceptVolume = InterceptVolumeToggle.IsOn;
    }

    private void OnAutoDetectAudioToggled(object sender, RoutedEventArgs e)
    {
        if (!_isLoading) SettingsModel.Shared.AutoDetectAudioOutput = AutoDetectAudioToggle.IsOn;
    }

    private void OnVolumeTargetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading) return;
        if (VolumeTargetCombo.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag?.ToString(), out int target))
        {
            SettingsModel.Shared.VolumeControlTarget = target;
        }
    }

    private void OnVolumeStepChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading) return;
        if (VolumeStepCombo.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag?.ToString(), out int step))
        {
            SettingsModel.Shared.VolumeStep = step;
        }
    }

    private void OnCaryDeviceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading) return;
        if (CaryDeviceCombo.SelectedItem is ComboBoxItem item)
        {
            SettingsModel.Shared.CaryAudioOutputDeviceName = item.Tag?.ToString() ?? "";
        }
    }

    private void OnCaryIpChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isLoading) SettingsModel.Shared.CaryAudioIP = CaryIpBox.Text;
    }

    private async void OnTestCaryConnectionClick(object sender, RoutedEventArgs e)
    {
        string ip = CaryIpBox.Text.Trim();
        if (string.IsNullOrEmpty(ip))
        {
            CaryTestStatusText.Text = "请输入 IP";
            CaryTestStatusText.Foreground = new SolidColorBrush(Colors.Orange);
            return;
        }

        CaryTestStatusText.Text = "测试中...";
        CaryTestStatusText.Foreground = new SolidColorBrush(Colors.Gold);
        bool ok = await CaryAudioController.Shared.ConnectAsync(ip);
        CaryTestStatusText.Text = ok ? "成功 ✔" : "失败 ✘";
        CaryTestStatusText.Foreground = new SolidColorBrush(ok ? Colors.LightGreen : Colors.OrangeRed);
    }

    private void OnCaryRangeChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_isLoading || double.IsNaN(args.NewValue)) return;
        SettingsModel.Shared.CaryVolumeMin = (int)Math.Max(0, CaryVolMinBox.Value);
        SettingsModel.Shared.CaryVolumeMax = (int)Math.Max(SettingsModel.Shared.CaryVolumeMin + 1, CaryVolMaxBox.Value);
    }

    private void OnTcpCommandChanged(object sender, TextChangedEventArgs e)
    {
        if (_isLoading) return;
        var s = SettingsModel.Shared;
        s.TcpStatusCmd = TcpStatusCmdBox.Text;
        s.TcpVolUpCmd = TcpVolUpCmdBox.Text;
        s.TcpVolDownCmd = TcpVolDownCmdBox.Text;
        s.TcpMuteCmd = TcpMuteCmdBox.Text;
        s.TcpVolSetCmd = TcpVolSetCmdBox.Text;
    }

    private void OnInterceptBrightnessToggled(object sender, RoutedEventArgs e)
    {
        if (!_isLoading) SettingsModel.Shared.InterceptBrightness = InterceptBrightnessToggle.IsOn;
    }

    private void OnBrightnessTargetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading) return;
        if (BrightnessTargetCombo.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag?.ToString(), out int target))
        {
            SettingsModel.Shared.BrightnessControlTarget = target;
        }
    }

    private void OnInterceptInputToggled(object sender, RoutedEventArgs e)
    {
        if (!_isLoading) SettingsModel.Shared.InterceptInputSwitch = InterceptInputSwitchToggle.IsOn;
    }

    private void OnVcpParamChanged(object sender, TextChangedEventArgs e)
    {
        if (_isLoading) return;
        SettingsModel.Shared.BrightnessVcpParam = BrightnessVcpBox.Text;
        SettingsModel.Shared.InputVcpParam = InputVcpBox.Text;
    }

    private void OnInputCooldownChanged(object? sender, double newValue)
    {
        int ms = (int)Math.Round(newValue);
        InputCooldownLabel.Text = $"{ms}ms";
        if (!_isLoading) SettingsModel.Shared.InputSwitchCooldown = ms;
    }
}
