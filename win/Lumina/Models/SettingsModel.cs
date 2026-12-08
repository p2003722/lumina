using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Lumina.Core;
using Microsoft.Win32;

namespace Lumina.Models;

public sealed class SettingsModel : INotifyPropertyChanged
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static SettingsModel Shared { get; } = new();

    private readonly string _settingsPath;
    private readonly bool _syncRegistry;
    private bool _suppressSave;

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? AutoDetectAudioSettingChanged;
    public event Action<int, string>? VolumeTargetSettingChanged;
    public event Action<bool>? TrayIconVisibilityChanged;

    public SettingsModel() : this(GetDefaultSettingsPath(), syncRegistry: true)
    {
    }

    public SettingsModel(string settingsPath, bool syncRegistry = false)
    {
        _settingsPath = settingsPath;
        _syncRegistry = syncRegistry;
        _suppressSave = true;
        ApplyDefaults();
        LoadFromDisk();
        _suppressSave = false;
        ShanghaiLogger.Shared.DebugEnabled = _debugMode;
    }

    public static string GetDefaultSettingsPath()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Lumina");
        return Path.Combine(dir, "settings.json");
    }

    // ── 亮度与音量范围/步长 ──
    private int _brightnessStep = 5;
    public int BrightnessStep { get => _brightnessStep; set => SetField(ref _brightnessStep, value); }

    private int _volumeStep = 5;
    public int VolumeStep { get => _volumeStep; set => SetField(ref _volumeStep, value); }

    private int _brightnessMin;
    public int BrightnessMin { get => _brightnessMin; set => SetField(ref _brightnessMin, value); }

    private int _brightnessMax = 100;
    public int BrightnessMax { get => _brightnessMax; set => SetField(ref _brightnessMax, value); }

    // ── 输入源 ──
    private int _inputSourceA = 27;
    public int InputSourceA { get => _inputSourceA; set => SetField(ref _inputSourceA, value); }

    private string _inputSourceAName = "USB-C";
    public string InputSourceAName { get => _inputSourceAName; set => SetField(ref _inputSourceAName, value); }

    private int _inputSourceB = 17;
    public int InputSourceB { get => _inputSourceB; set => SetField(ref _inputSourceB, value); }

    private string _inputSourceBName = "HDMI-1";
    public string InputSourceBName { get => _inputSourceBName; set => SetField(ref _inputSourceBName, value); }

    // ── HUD ──
    private bool _showBrightnessHud = true;
    public bool ShowBrightnessHud { get => _showBrightnessHud; set => SetField(ref _showBrightnessHud, value); }

    private double _hudDuration = 1.2;
    public double HudDuration { get => _hudDuration; set => SetField(ref _hudDuration, value); }

    private HudPosition _hudPosition = HudPosition.BottomCenter;
    public HudPosition HudPosition { get => _hudPosition; set => SetField(ref _hudPosition, value); }

    private HudStyle _hudStyle = HudStyle.Compact;
    public HudStyle HudStyle { get => _hudStyle; set => SetField(ref _hudStyle, value); }

    // ── 按键拦截开关 ──
    private bool _interceptBrightness = true;
    public bool InterceptBrightness { get => _interceptBrightness; set => SetField(ref _interceptBrightness, value); }

    private bool _interceptInputSwitch = true;
    public bool InterceptInputSwitch { get => _interceptInputSwitch; set => SetField(ref _interceptInputSwitch, value); }

    private bool _interceptVolume = true;
    public bool InterceptVolume { get => _interceptVolume; set => SetField(ref _interceptVolume, value); }

    // ── 控制目标与同步 ──
    // 0: 仅外接显示器 (DDC), 1: 系统自带背光 (WMI), 2: 内外硬件同步联动
    private int _brightnessControlTarget;
    public int BrightnessControlTarget { get => _brightnessControlTarget; set => SetField(ref _brightnessControlTarget, value); }

    private bool _syncAllDisplaysBrightness;
    public bool SyncAllDisplaysBrightness { get => _syncAllDisplaysBrightness; set => SetField(ref _syncAllDisplaysBrightness, value); }

    private bool _autoDetectAudioOutput = true;
    public bool AutoDetectAudioOutput
    {
        get => _autoDetectAudioOutput;
        set
        {
            if (SetField(ref _autoDetectAudioOutput, value) && !_suppressSave && value)
            {
                AutoDetectAudioSettingChanged?.Invoke();
            }
        }
    }

    private string _caryAudioOutputDeviceName = "";
    public string CaryAudioOutputDeviceName
    {
        get => _caryAudioOutputDeviceName;
        set
        {
            if (SetField(ref _caryAudioOutputDeviceName, value) && !_suppressSave && _autoDetectAudioOutput)
            {
                AutoDetectAudioSettingChanged?.Invoke();
            }
        }
    }

    // 0: 仅外接显示器 (DDC), 1: Windows 系统音量, 2: 内外硬件同步联动, 3: Cary Audio 网络播放器
    private int _volumeControlTarget;
    public int VolumeControlTarget
    {
        get => _volumeControlTarget;
        set
        {
            if (SetField(ref _volumeControlTarget, value) && !_suppressSave)
            {
                VolumeTargetSettingChanged?.Invoke(value, _caryAudioIP);
            }
        }
    }

    private string _caryAudioIP = "";
    public string CaryAudioIP
    {
        get => _caryAudioIP;
        set
        {
            if (SetField(ref _caryAudioIP, value) && !_suppressSave && _volumeControlTarget == 3)
            {
                VolumeTargetSettingChanged?.Invoke(_volumeControlTarget, value);
            }
        }
    }

    private int _caryVolumeMin;
    public int CaryVolumeMin { get => _caryVolumeMin; set => SetField(ref _caryVolumeMin, value); }

    private int _caryVolumeMax = 40;
    public int CaryVolumeMax { get => _caryVolumeMax; set => SetField(ref _caryVolumeMax, value); }

    // ── Windows 快捷键绑定 ──
    private KeyBinding _keyBrightnessUp = DefaultBrightnessUp();
    public KeyBinding KeyBrightnessUp { get => _keyBrightnessUp; set => SetField(ref _keyBrightnessUp, value); }

    private KeyBinding _keyBrightnessDown = DefaultBrightnessDown();
    public KeyBinding KeyBrightnessDown { get => _keyBrightnessDown; set => SetField(ref _keyBrightnessDown, value); }

    private KeyBinding _keyInputSwitch = DefaultInputSwitch();
    public KeyBinding KeyInputSwitch { get => _keyInputSwitch; set => SetField(ref _keyInputSwitch, value); }

    private KeyBinding _keyVolumeUp = DefaultVolumeUp();
    public KeyBinding KeyVolumeUp { get => _keyVolumeUp; set => SetField(ref _keyVolumeUp, value); }

    private KeyBinding _keyVolumeDown = DefaultVolumeDown();
    public KeyBinding KeyVolumeDown { get => _keyVolumeDown; set => SetField(ref _keyVolumeDown, value); }

    private KeyBinding _keyVolumeMute = DefaultVolumeMute();
    public KeyBinding KeyVolumeMute { get => _keyVolumeMute; set => SetField(ref _keyVolumeMute, value); }

    [JsonIgnore]
    public bool IsRecordingKey { get; set; }

    // ── DDC/CI 信号自定义 ──
    private string _brightnessVcpParam = "luminance";
    public string BrightnessVcpParam { get => _brightnessVcpParam; set => SetField(ref _brightnessVcpParam, value); }

    private string _inputVcpParam = "input";
    public string InputVcpParam { get => _inputVcpParam; set => SetField(ref _inputVcpParam, value); }

    // ── TCP 音量控制信号 (Cary Audio) ──
    private string _tcpStatusCmd = "status";
    public string TcpStatusCmd { get => _tcpStatusCmd; set => SetField(ref _tcpStatusCmd, value); }

    private string _tcpVolUpCmd = "";
    public string TcpVolUpCmd { get => _tcpVolUpCmd; set => SetField(ref _tcpVolUpCmd, value); }

    private string _tcpVolDownCmd = "";
    public string TcpVolDownCmd { get => _tcpVolDownCmd; set => SetField(ref _tcpVolDownCmd, value); }

    private string _tcpMuteCmd = "";
    public string TcpMuteCmd { get => _tcpMuteCmd; set => SetField(ref _tcpMuteCmd, value); }

    private string _tcpVolSetCmd = "dmsvolume %d";
    public string TcpVolSetCmd { get => _tcpVolSetCmd; set => SetField(ref _tcpVolSetCmd, value); }

    // ── 通用 ──
    private bool _launchAtLogin;
    public bool LaunchAtLogin
    {
        get => _launchAtLogin;
        set
        {
            if (SetField(ref _launchAtLogin, value) && _syncRegistry && !_suppressSave)
            {
                UpdateStartupRegistry(value);
            }
        }
    }

    private bool _showTrayIcon = true;
    public bool ShowTrayIcon
    {
        get => _showTrayIcon;
        set
        {
            if (SetField(ref _showTrayIcon, value) && !_suppressSave)
            {
                TrayIconVisibilityChanged?.Invoke(value);
            }
        }
    }

    private bool _debugMode;
    public bool DebugMode
    {
        get => _debugMode;
        set
        {
            if (SetField(ref _debugMode, value))
            {
                ShanghaiLogger.Shared.DebugEnabled = value;
            }
        }
    }

    // ── 防抖与冷却 ──
    private int _throttleDelay = 150;
    public int ThrottleDelay { get => _throttleDelay; set => SetField(ref _throttleDelay, value); }

    private int _inputSwitchCooldown = 1000;
    public int InputSwitchCooldown { get => _inputSwitchCooldown; set => SetField(ref _inputSwitchCooldown, value); }

    public void ResetToDefaults()
    {
        _suppressSave = true;
        ApplyDefaults();
        _suppressSave = false;
        Save();
        ShanghaiLogger.Shared.DebugEnabled = _debugMode;
        if (_syncRegistry) UpdateStartupRegistry(_launchAtLogin);
        TrayIconVisibilityChanged?.Invoke(_showTrayIcon);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    public void Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(_settingsPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var dto = SettingsDto.FromModel(this);
            var json = JsonSerializer.Serialize(dto, JsonOptions);
            var tempPath = _settingsPath + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _settingsPath, overwrite: true);
        }
        catch (Exception ex)
        {
            ShanghaiLogger.Shared.Error($"保存设置失败: {ex.Message}");
        }
    }

    private void LoadFromDisk()
    {
        if (!File.Exists(_settingsPath)) return;
        try
        {
            var json = File.ReadAllText(_settingsPath);
            var dto = JsonSerializer.Deserialize<SettingsDto>(json, JsonOptions);
            dto?.ApplyTo(this);
        }
        catch (Exception ex)
        {
            ShanghaiLogger.Shared.Warning($"读取设置失败，使用默认配置: {ex.Message}");
        }
    }

    private void ApplyDefaults()
    {
        _brightnessStep = 5;
        _volumeStep = 5;
        _brightnessMin = 0;
        _brightnessMax = 100;
        _inputSourceA = 27;
        _inputSourceAName = "USB-C";
        _inputSourceB = 17;
        _inputSourceBName = "HDMI-1";
        _showBrightnessHud = true;
        _hudDuration = 1.2;
        _hudPosition = HudPosition.BottomCenter;
        _hudStyle = HudStyle.Compact;
        _interceptBrightness = true;
        _interceptInputSwitch = true;
        _interceptVolume = true;
        _brightnessControlTarget = 0;
        _syncAllDisplaysBrightness = false;
        _autoDetectAudioOutput = true;
        _caryAudioOutputDeviceName = "";
        _volumeControlTarget = 0;
        _caryAudioIP = "";
        _caryVolumeMin = 0;
        _caryVolumeMax = 40;
        _keyBrightnessUp = DefaultBrightnessUp();
        _keyBrightnessDown = DefaultBrightnessDown();
        _keyInputSwitch = DefaultInputSwitch();
        _keyVolumeUp = DefaultVolumeUp();
        _keyVolumeDown = DefaultVolumeDown();
        _keyVolumeMute = DefaultVolumeMute();
        _brightnessVcpParam = "luminance";
        _inputVcpParam = "input";
        _tcpStatusCmd = "status";
        _tcpVolUpCmd = "";
        _tcpVolDownCmd = "";
        _tcpMuteCmd = "";
        _tcpVolSetCmd = "dmsvolume %d";
        _launchAtLogin = false;
        _showTrayIcon = true;
        _debugMode = false;
        _throttleDelay = 150;
        _inputSwitchCooldown = 1000;
    }

    private static KeyBinding DefaultBrightnessUp() => new() { VirtualKey = -1, HidConsumerUsage = KeyBinding.HidUsageBrightnessUp };
    private static KeyBinding DefaultBrightnessDown() => new() { VirtualKey = -1, HidConsumerUsage = KeyBinding.HidUsageBrightnessDown };
    private static KeyBinding DefaultInputSwitch() => new() { VirtualKey = 0x73, Ctrl = true, Alt = true };    // Ctrl+Alt+F4
    private static KeyBinding DefaultVolumeUp() => new() { VirtualKey = 0xAF };                                // VK_VOLUME_UP
    private static KeyBinding DefaultVolumeDown() => new() { VirtualKey = 0xAE };                              // VK_VOLUME_DOWN
    private static KeyBinding DefaultVolumeMute() => new() { VirtualKey = 0xAD };                              // VK_VOLUME_MUTE

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        if (!_suppressSave)
        {
            Save();
        }
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        return true;
    }

    private static void UpdateStartupRegistry(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (key == null) return;

            if (enable)
            {
                var exePath = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exePath))
                {
                    key.SetValue("Lumina", $"\"{exePath}\" --autostart");
                }
            }
            else
            {
                key.DeleteValue("Lumina", throwOnMissingValue: false);
            }
        }
        catch (Exception ex)
        {
            ShanghaiLogger.Shared.Error($"更新开机自启注册表失败: {ex.Message}");
        }
    }

    private sealed class SettingsDto
    {
        public int BrightnessStep { get; set; }
        public int VolumeStep { get; set; }
        public int BrightnessMin { get; set; }
        public int BrightnessMax { get; set; }
        public int InputSourceA { get; set; }
        public string InputSourceAName { get; set; } = "USB-C";
        public int InputSourceB { get; set; }
        public string InputSourceBName { get; set; } = "HDMI-1";
        public bool ShowBrightnessHud { get; set; }
        public double HudDuration { get; set; }
        public HudPosition HudPosition { get; set; }
        public HudStyle HudStyle { get; set; }
        public bool InterceptBrightness { get; set; }
        public bool InterceptInputSwitch { get; set; }
        public bool InterceptVolume { get; set; }
        public int BrightnessControlTarget { get; set; }
        public bool SyncAllDisplaysBrightness { get; set; }
        public bool AutoDetectAudioOutput { get; set; }
        public string CaryAudioOutputDeviceName { get; set; } = "";
        public int VolumeControlTarget { get; set; }
        public string CaryAudioIP { get; set; } = "";
        public int CaryVolumeMin { get; set; }
        public int CaryVolumeMax { get; set; }
        public KeyBinding? KeyBrightnessUp { get; set; }
        public KeyBinding? KeyBrightnessDown { get; set; }
        public KeyBinding? KeyInputSwitch { get; set; }
        public KeyBinding? KeyVolumeUp { get; set; }
        public KeyBinding? KeyVolumeDown { get; set; }
        public KeyBinding? KeyVolumeMute { get; set; }
        public string BrightnessVcpParam { get; set; } = "luminance";
        public string InputVcpParam { get; set; } = "input";
        public string TcpStatusCmd { get; set; } = "status";
        public string TcpVolUpCmd { get; set; } = "";
        public string TcpVolDownCmd { get; set; } = "";
        public string TcpMuteCmd { get; set; } = "";
        public string TcpVolSetCmd { get; set; } = "dmsvolume %d";
        public bool LaunchAtLogin { get; set; }
        public bool ShowTrayIcon { get; set; }
        public bool DebugMode { get; set; }
        public int ThrottleDelay { get; set; }
        public int InputSwitchCooldown { get; set; }

        public static SettingsDto FromModel(SettingsModel m) => new()
        {
            BrightnessStep = m.BrightnessStep,
            VolumeStep = m.VolumeStep,
            BrightnessMin = m.BrightnessMin,
            BrightnessMax = m.BrightnessMax,
            InputSourceA = m.InputSourceA,
            InputSourceAName = m.InputSourceAName,
            InputSourceB = m.InputSourceB,
            InputSourceBName = m.InputSourceBName,
            ShowBrightnessHud = m.ShowBrightnessHud,
            HudDuration = m.HudDuration,
            HudPosition = m.HudPosition,
            HudStyle = m.HudStyle,
            InterceptBrightness = m.InterceptBrightness,
            InterceptInputSwitch = m.InterceptInputSwitch,
            InterceptVolume = m.InterceptVolume,
            BrightnessControlTarget = m.BrightnessControlTarget,
            SyncAllDisplaysBrightness = m.SyncAllDisplaysBrightness,
            AutoDetectAudioOutput = m.AutoDetectAudioOutput,
            CaryAudioOutputDeviceName = m.CaryAudioOutputDeviceName,
            VolumeControlTarget = m.VolumeControlTarget,
            CaryAudioIP = m.CaryAudioIP,
            CaryVolumeMin = m.CaryVolumeMin,
            CaryVolumeMax = m.CaryVolumeMax,
            KeyBrightnessUp = m.KeyBrightnessUp,
            KeyBrightnessDown = m.KeyBrightnessDown,
            KeyInputSwitch = m.KeyInputSwitch,
            KeyVolumeUp = m.KeyVolumeUp,
            KeyVolumeDown = m.KeyVolumeDown,
            KeyVolumeMute = m.KeyVolumeMute,
            BrightnessVcpParam = m.BrightnessVcpParam,
            InputVcpParam = m.InputVcpParam,
            TcpStatusCmd = m.TcpStatusCmd,
            TcpVolUpCmd = m.TcpVolUpCmd,
            TcpVolDownCmd = m.TcpVolDownCmd,
            TcpMuteCmd = m.TcpMuteCmd,
            TcpVolSetCmd = m.TcpVolSetCmd,
            LaunchAtLogin = m.LaunchAtLogin,
            ShowTrayIcon = m.ShowTrayIcon,
            DebugMode = m.DebugMode,
            ThrottleDelay = m.ThrottleDelay,
            InputSwitchCooldown = m.InputSwitchCooldown
        };

        public void ApplyTo(SettingsModel m)
        {
            m._brightnessStep = BrightnessStep is 1 or 2 or 5 or 10 or 20 ? BrightnessStep : 5;
            m._volumeStep = VolumeStep is 1 or 2 or 5 or 10 or 20 ? VolumeStep : 5;
            m._brightnessMin = StepMath.Clamp(BrightnessMin, 0, 50);
            m._brightnessMax = StepMath.Clamp(BrightnessMax, 50, 100);
            if (InputSourceA > 0) m._inputSourceA = InputSourceA;
            if (!string.IsNullOrWhiteSpace(InputSourceAName)) m._inputSourceAName = InputSourceAName;
            if (InputSourceB > 0) m._inputSourceB = InputSourceB;
            if (!string.IsNullOrWhiteSpace(InputSourceBName)) m._inputSourceBName = InputSourceBName;
            m._showBrightnessHud = ShowBrightnessHud;
            m._hudDuration = HudDuration is >= 0.5 and <= 5.0 ? HudDuration : 1.2;
            m._hudPosition = HudPosition;
            m._hudStyle = HudStyle;
            m._interceptBrightness = InterceptBrightness;
            m._interceptInputSwitch = InterceptInputSwitch;
            m._interceptVolume = InterceptVolume;
            m._brightnessControlTarget = StepMath.Clamp(BrightnessControlTarget, 0, 2);
            m._syncAllDisplaysBrightness = SyncAllDisplaysBrightness;
            m._autoDetectAudioOutput = AutoDetectAudioOutput;
            m._caryAudioOutputDeviceName = CaryAudioOutputDeviceName ?? "";
            m._volumeControlTarget = StepMath.Clamp(VolumeControlTarget, 0, 3);
            m._caryAudioIP = CaryAudioIP ?? "";
            m._caryVolumeMin = Math.Max(0, CaryVolumeMin);
            m._caryVolumeMax = CaryVolumeMax > m._caryVolumeMin ? CaryVolumeMax : m._caryVolumeMin + 40;
            if (KeyBrightnessUp != null) m._keyBrightnessUp = KeyBrightnessUp;
            if (KeyBrightnessDown != null) m._keyBrightnessDown = KeyBrightnessDown;
            if (KeyInputSwitch != null) m._keyInputSwitch = KeyInputSwitch;
            if (KeyVolumeUp != null) m._keyVolumeUp = KeyVolumeUp;
            if (KeyVolumeDown != null) m._keyVolumeDown = KeyVolumeDown;
            if (KeyVolumeMute != null) m._keyVolumeMute = KeyVolumeMute;
            if (!string.IsNullOrWhiteSpace(BrightnessVcpParam)) m._brightnessVcpParam = BrightnessVcpParam;
            if (!string.IsNullOrWhiteSpace(InputVcpParam)) m._inputVcpParam = InputVcpParam;
            m._tcpStatusCmd = TcpStatusCmd ?? "status";
            m._tcpVolUpCmd = TcpVolUpCmd ?? "";
            m._tcpVolDownCmd = TcpVolDownCmd ?? "";
            m._tcpMuteCmd = TcpMuteCmd ?? "";
            m._tcpVolSetCmd = string.IsNullOrWhiteSpace(TcpVolSetCmd) ? "dmsvolume %d" : TcpVolSetCmd;
            m._launchAtLogin = LaunchAtLogin;
            m._showTrayIcon = ShowTrayIcon;
            m._debugMode = DebugMode;
            m._throttleDelay = ThrottleDelay > 0 ? ThrottleDelay : 150;
            m._inputSwitchCooldown = InputSwitchCooldown >= 200 ? InputSwitchCooldown : 1000;
        }
    }
}
