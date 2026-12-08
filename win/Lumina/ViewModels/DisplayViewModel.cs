using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Lumina.Core;
using Lumina.Models;
using Lumina.Services;
using Microsoft.UI.Dispatching;

namespace Lumina.ViewModels;

public sealed class DisplayItem : INotifyPropertyChanged
{
    public int Id { get; init; }

    private string _name = "";
    public string Name { get => _name; set { _name = value; OnPropertyChanged(); } }

    private string _resolution = "";
    public string Resolution { get => _resolution; set { _resolution = value; OnPropertyChanged(); } }

    private int _brightness = 50;
    public int Brightness { get => _brightness; set { _brightness = value; OnPropertyChanged(); } }

    private int _volume = 50;
    public int Volume { get => _volume; set { _volume = value; OnPropertyChanged(); } }

    public bool IsPrimary { get; init; }
    public bool IsBuiltin { get; init; }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class DisplayViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly DispatcherQueue? _uiQueue;
    private System.Threading.Timer? _hardwarePollTimer;

    public BrightnessController BrightnessController { get; } = new();
    public MonitorVolumeController MonitorVolumeController { get; } = new();
    public InputSourceController InputSourceController { get; } = new();
    public KeyboardHookService KeyboardHook { get; } = new();
    public NativeOsdSuppressor OsdSuppressor { get; } = new();

    public ObservableCollection<DisplayItem> Displays { get; } = new();

    private int _activeDisplayId = 1;
    public int ActiveDisplayId
    {
        get => _activeDisplayId;
        set
        {
            if (_activeDisplayId != value)
            {
                _activeDisplayId = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ActiveDisplayName));
                OnPropertyChanged(nameof(CurrentBrightness));
            }
        }
    }

    private int _targetAudioVolume = 50;
    public int TargetAudioVolume
    {
        get => _targetAudioVolume;
        set { if (_targetAudioVolume != value) { _targetAudioVolume = value; OnPropertyChanged(); } }
    }

    private bool _isInterceptorActive;
    public bool IsInterceptorActive
    {
        get => _isInterceptorActive;
        set { if (_isInterceptorActive != value) { _isInterceptorActive = value; OnPropertyChanged(); } }
    }

    private string _lastActionLog = "就绪";
    public string LastActionLog
    {
        get => _lastActionLog;
        set { if (_lastActionLog != value) { _lastActionLog = value; OnPropertyChanged(); } }
    }

    public int CurrentBrightness => Displays.FirstOrDefault(d => d.Id == ActiveDisplayId)?.Brightness ?? 50;

    public string ActiveDisplayName =>
        Displays.FirstOrDefault(d => d.Id == ActiveDisplayId)?.Name ?? "未知显示器";

    public string AudioTargetLabel
    {
        get
        {
            string targetName = SettingsModel.Shared.VolumeControlTarget switch
            {
                1 => "系统音量",
                2 => "联动音量",
                3 => "Cary Audio",
                _ => "外接显示器"
            };
            var dev = AudioOutputManager.Shared.CurrentOutputDevice;
            return dev != null ? $"{targetName} · {dev.Name}" : targetName;
        }
    }

    public event Action<int, int, HudType>? HudRequested;
    public event Action<string, int, int>? InputHudRequested;
    public event PropertyChangedEventHandler? PropertyChanged;

    public DisplayViewModel(DispatcherQueue? uiQueue)
    {
        _uiQueue = uiQueue;
        BindEvents();
    }

    public void Initialize()
    {
        Task.Run(() =>
        {
            var screens = ScreenLocator.GetAllScreens();
            foreach (var s in screens)
            {
                int b = BrightnessController.InitializeDisplay(s.Index);
                int v = MonitorVolumeController.InitializeDisplay(s.Index);
                ShanghaiLogger.Shared.Info($"显示器 {s.Index} ({s.FriendlyName}) 初始化完成 - 亮度: {b}%, 音量: {v}%");
            }
            RefreshDisplays();
        });

        AudioOutputManager.Shared.StartMonitoring();
        IsInterceptorActive = KeyboardHook.Start();
        OsdSuppressor.Start();

        if (SettingsModel.Shared.VolumeControlTarget == 3 && !string.IsNullOrWhiteSpace(SettingsModel.Shared.CaryAudioIP))
        {
            _ = CaryAudioController.Shared.ConnectAsync(SettingsModel.Shared.CaryAudioIP);
        }

        _hardwarePollTimer = new System.Threading.Timer(_ => PollHardware(), null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(15));
    }

    private void BindEvents()
    {
        SettingsModel.Shared.AutoDetectAudioSettingChanged += () => AudioOutputManager.Shared.RefreshNow();
        SettingsModel.Shared.VolumeTargetSettingChanged += (target, ip) =>
        {
            if (target == 3 && !string.IsNullOrWhiteSpace(ip))
            {
                _ = CaryAudioController.Shared.ConnectAsync(ip);
            }
            else if (target != 3)
            {
                CaryAudioController.Shared.Disconnect();
            }
            RefreshDisplays();
        };

        AudioOutputManager.Shared.DevicesChanged += () => RunOnUi(() =>
        {
            OnPropertyChanged(nameof(AudioTargetLabel));
            RefreshDisplays();
        });

        AudioOutputManager.Shared.TargetAutoSwitched += (_, _) => RunOnUi(() =>
        {
            OnPropertyChanged(nameof(AudioTargetLabel));
            RefreshDisplays();
        });

        CaryAudioController.Shared.VolumeChanged += pct => RunOnUi(() =>
        {
            if (SettingsModel.Shared.VolumeControlTarget == 3)
            {
                TargetAudioVolume = pct;
            }
        });

        KeyboardHook.BrightnessDownPressed += HandleBrightnessDownKey;
        KeyboardHook.BrightnessUpPressed += HandleBrightnessUpKey;
        KeyboardHook.InputSwitchPressed += HandleInputSwitchKey;
        KeyboardHook.VolumeDownPressed += HandleVolumeDownKey;
        KeyboardHook.VolumeUpPressed += HandleVolumeUpKey;
        KeyboardHook.VolumeMutePressed += HandleVolumeMuteKey;
        KeyboardHook.KeyCaptured += captured =>
        {
            if (captured.HidConsumerUsage > 0)
            {
                OsdSuppressor.SuppressBriefly();
            }
        };
    }

    public void RefreshDisplays()
    {
        var screens = ScreenLocator.GetAllScreens();
        var cursorScreen = ScreenLocator.CurrentScreenInfo();
        int target = SettingsModel.Shared.VolumeControlTarget;

        int audioVol = target switch
        {
            3 => CaryAudioController.Shared.CurrentVolumePercentage,
            1 => AudioOutputManager.Shared.GetSystemVolume(),
            _ => MonitorVolumeController.CurrentVolume(cursorScreen.Index)
        };

        RunOnUi(() =>
        {
            Displays.Clear();
            foreach (var s in screens)
            {
                Displays.Add(new DisplayItem
                {
                    Id = s.Index,
                    Name = s.DisplayTitle,
                    Resolution = s.ResolutionText,
                    Brightness = BrightnessController.CurrentBrightness(s.Index),
                    Volume = MonitorVolumeController.CurrentVolume(s.Index),
                    IsPrimary = s.IsPrimary,
                    IsBuiltin = s.IsBuiltin
                });
            }

            if (Displays.All(d => d.Id != ActiveDisplayId))
            {
                ActiveDisplayId = cursorScreen.Index;
            }
            else
            {
                OnPropertyChanged(nameof(ActiveDisplayName));
                OnPropertyChanged(nameof(CurrentBrightness));
            }

            TargetAudioVolume = audioVol;
            OnPropertyChanged(nameof(AudioTargetLabel));
        });
    }

    public void SetBrightness(int value, int displayId)
    {
        int clamped = StepMath.Clamp(value, SettingsModel.Shared.BrightnessMin, SettingsModel.Shared.BrightnessMax);
        if (SettingsModel.Shared.SyncAllDisplaysBrightness)
        {
            foreach (var item in Displays)
            {
                BrightnessController.SetBrightness(item.Id, clamped);
                item.Brightness = clamped;
            }
            LastActionLog = $"双屏同步亮度 → {clamped}%";
        }
        else
        {
            BrightnessController.SetBrightness(displayId, clamped);
            var target = Displays.FirstOrDefault(d => d.Id == displayId);
            if (target != null) target.Brightness = clamped;
            LastActionLog = $"亮度已调节至 {clamped}%";
        }
        OnPropertyChanged(nameof(CurrentBrightness));
    }

    public void IncreaseBrightness(int displayId)
    {
        int val = BrightnessController.IncreaseBrightness(displayId);
        ApplyBrightnessResult(displayId, val, "+");
    }

    public void DecreaseBrightness(int displayId)
    {
        int val = BrightnessController.DecreaseBrightness(displayId);
        ApplyBrightnessResult(displayId, val, "-");
    }

    private void ApplyBrightnessResult(int displayId, int val, string dir)
    {
        RunOnUi(() =>
        {
            if (SettingsModel.Shared.SyncAllDisplaysBrightness)
            {
                foreach (var item in Displays)
                {
                    if (item.Id != displayId) BrightnessController.SetBrightness(item.Id, val);
                    item.Brightness = val;
                }
                LastActionLog = $"双屏同步亮度 {dir} → {val}%";
            }
            else
            {
                var target = Displays.FirstOrDefault(d => d.Id == displayId);
                if (target != null) target.Brightness = val;
                LastActionLog = $"亮度 {dir} → {val}%";
            }
            OnPropertyChanged(nameof(CurrentBrightness));
        });
    }

    public void SetVolume(int value, int displayId)
    {
        int target = SettingsModel.Shared.VolumeControlTarget;
        int clamped = StepMath.Clamp(value, 0, 100);

        if (target == 3)
        {
            _ = CaryAudioController.Shared.SetVolumeByPercentageAsync(clamped);
            TargetAudioVolume = clamped;
        }
        else if (target == 1)
        {
            Task.Run(() => AudioOutputManager.Shared.SetSystemVolume(clamped));
            TargetAudioVolume = clamped;
        }
        else
        {
            MonitorVolumeController.SetVolume(displayId, clamped);
            if (target == 2)
            {
                Task.Run(() => AudioOutputManager.Shared.SetSystemVolume(clamped));
            }
            TargetAudioVolume = clamped;
            var disp = Displays.FirstOrDefault(d => d.Id == displayId);
            if (disp != null) disp.Volume = clamped;
        }
        LastActionLog = $"音量已调节至 {clamped}%";
    }

    public void IncreaseVolume(int displayId)
    {
        int target = SettingsModel.Shared.VolumeControlTarget;
        int step = SettingsModel.Shared.VolumeStep;

        if (target == 3)
        {
            Task.Run(async () =>
            {
                int pct = await CaryAudioController.Shared.IncreaseVolumeAsync(step);
                RunOnUi(() =>
                {
                    TargetAudioVolume = pct;
                    LastActionLog = $"Cary 音量 +{step} → {pct}%";
                });
            });
        }
        else if (target == 1)
        {
            Task.Run(() =>
            {
                int vol = AudioOutputManager.Shared.IncreaseSystemVolume();
                RunOnUi(() =>
                {
                    TargetAudioVolume = vol;
                    LastActionLog = $"系统音量 +{step} → {vol}%";
                });
            });
        }
        else
        {
            int newVal = MonitorVolumeController.IncreaseVolume(displayId);
            if (target == 2) Task.Run(() => AudioOutputManager.Shared.IncreaseSystemVolume());
            TargetAudioVolume = newVal;
            var disp = Displays.FirstOrDefault(d => d.Id == displayId);
            if (disp != null) disp.Volume = newVal;
            LastActionLog = $"音量 +{step} → {newVal}%";
        }
    }

    public void DecreaseVolume(int displayId)
    {
        int target = SettingsModel.Shared.VolumeControlTarget;
        int step = SettingsModel.Shared.VolumeStep;

        if (target == 3)
        {
            Task.Run(async () =>
            {
                int pct = await CaryAudioController.Shared.DecreaseVolumeAsync(step);
                RunOnUi(() =>
                {
                    TargetAudioVolume = pct;
                    LastActionLog = $"Cary 音量 -{step} → {pct}%";
                });
            });
        }
        else if (target == 1)
        {
            Task.Run(() =>
            {
                int vol = AudioOutputManager.Shared.DecreaseSystemVolume();
                RunOnUi(() =>
                {
                    TargetAudioVolume = vol;
                    LastActionLog = $"系统音量 -{step} → {vol}%";
                });
            });
        }
        else
        {
            int newVal = MonitorVolumeController.DecreaseVolume(displayId);
            if (target == 2) Task.Run(() => AudioOutputManager.Shared.DecreaseSystemVolume());
            TargetAudioVolume = newVal;
            var disp = Displays.FirstOrDefault(d => d.Id == displayId);
            if (disp != null) disp.Volume = newVal;
            LastActionLog = $"音量 -{step} → {newVal}%";
        }
    }

    public void ToggleMute(int displayId)
    {
        int target = SettingsModel.Shared.VolumeControlTarget;
        if (target == 3)
        {
            Task.Run(async () =>
            {
                int pct = await CaryAudioController.Shared.ToggleMuteAsync();
                RunOnUi(() => TargetAudioVolume = pct);
            });
        }
        else if (target == 1)
        {
            Task.Run(() =>
            {
                int vol = AudioOutputManager.Shared.ToggleSystemMute();
                RunOnUi(() => TargetAudioVolume = vol);
            });
        }
        else
        {
            int newVal = MonitorVolumeController.ToggleMute(displayId);
            if (target == 2) Task.Run(() => AudioOutputManager.Shared.ToggleSystemMute());
            TargetAudioVolume = newVal;
            var disp = Displays.FirstOrDefault(d => d.Id == displayId);
            if (disp != null) disp.Volume = newVal;
        }
    }

    public void SwitchInput(int displayId)
    {
        InputSwitchResult result = SettingsModel.Shared.SyncAllDisplaysBrightness
            ? InputSourceController.SwitchInputAll(displayId)
            : InputSourceController.SwitchInput(displayId);

        RunOnUi(() => LastActionLog = $"输入源 → {result.StatusMessage}");
        if (result.Triggered && SettingsModel.Shared.ShowBrightnessHud)
        {
            RunOnUi(() => InputHudRequested?.Invoke(result.TargetName, result.TargetVcp, displayId));
        }
    }

    public void SwitchToInputExplicit(int displayId, int targetVcp, string targetName)
    {
        InputSwitchResult result = InputSourceController.SwitchToExplicit(
            displayId,
            targetVcp,
            targetName,
            SettingsModel.Shared.SyncAllDisplaysBrightness);

        RunOnUi(() => LastActionLog = $"输入源 → {result.StatusMessage}");
        if (result.Triggered && SettingsModel.Shared.ShowBrightnessHud)
        {
            RunOnUi(() => InputHudRequested?.Invoke(result.TargetName, result.TargetVcp, displayId));
        }
    }

    private void HandleBrightnessDownKey() => AdjustBrightnessFromKey(up: false);
    private void HandleBrightnessUpKey() => AdjustBrightnessFromKey(up: true);

    private void AdjustBrightnessFromKey(bool up)
    {
        OsdSuppressor.SuppressBriefly();
        var screen = ScreenLocator.CurrentScreenInfo();
        int displayId = screen.Index;
        int target = SettingsModel.Shared.BrightnessControlTarget;
        bool syncAll = SettingsModel.Shared.SyncAllDisplaysBrightness;

        int newVal = 50;
        if (syncAll)
        {
            newVal = up
                ? BrightnessController.IncreaseBrightness(displayId)
                : BrightnessController.DecreaseBrightness(displayId);

            foreach (var s in ScreenLocator.GetAllScreens().Where(s => s.Index != displayId))
            {
                BrightnessController.SetBrightness(s.Index, newVal);
            }
        }
        else if (screen.IsBuiltin)
        {
            newVal = up
                ? BrightnessController.IncreaseBrightness(displayId)
                : BrightnessController.DecreaseBrightness(displayId);
        }
        else
        {
            if (target is 0 or 2)
            {
                newVal = up
                    ? BrightnessController.IncreaseBrightness(displayId)
                    : BrightnessController.DecreaseBrightness(displayId);
            }
            if (target is 1 or 2)
            {
                var builtin = ScreenLocator.GetAllScreens().FirstOrDefault(s => s.IsBuiltin);
                if (builtin != null)
                {
                    int bVal = up
                        ? BrightnessController.IncreaseBrightness(builtin.Index)
                        : BrightnessController.DecreaseBrightness(builtin.Index);
                    if (target == 1) newVal = bVal;
                }
                else if (target == 1 && WmiBrightnessService.TryGetBrightness(out int curWmi))
                {
                    int step = SettingsModel.Shared.BrightnessStep;
                    int next = up ? Math.Min(100, curWmi + step) : Math.Max(0, curWmi - step);
                    WmiBrightnessService.SetBrightness(next);
                    newVal = next;
                }
            }
        }

        RefreshDisplays();
        RequestHud(newVal, displayId, HudType.Brightness);
    }

    private void HandleInputSwitchKey()
    {
        int displayId = ScreenLocator.CurrentDisplayIndex();
        SwitchInput(displayId);
    }

    private void HandleVolumeDownKey() => AdjustVolumeFromKey(up: false);
    private void HandleVolumeUpKey() => AdjustVolumeFromKey(up: true);

    private void AdjustVolumeFromKey(bool up)
    {
        OsdSuppressor.SuppressBriefly();
        var screen = ScreenLocator.CurrentScreenInfo();
        int displayId = screen.Index;
        int target = SettingsModel.Shared.VolumeControlTarget;
        int step = SettingsModel.Shared.VolumeStep;

        if (target == 3)
        {
            Task.Run(async () =>
            {
                int pct = up
                    ? await CaryAudioController.Shared.IncreaseVolumeAsync(step)
                    : await CaryAudioController.Shared.DecreaseVolumeAsync(step);
                RunOnUi(() => TargetAudioVolume = pct);
                RequestHud(pct, displayId, HudType.Volume);
            });
            return;
        }

        if (screen.IsBuiltin || target == 1)
        {
            int vol = up
                ? AudioOutputManager.Shared.IncreaseSystemVolume()
                : AudioOutputManager.Shared.DecreaseSystemVolume();
            RunOnUi(() => TargetAudioVolume = vol);
            RequestHud(vol, displayId, HudType.Volume);
            return;
        }

        int newVol = up
            ? MonitorVolumeController.IncreaseVolume(displayId)
            : MonitorVolumeController.DecreaseVolume(displayId);
        if (target == 2)
        {
            _ = up
                ? AudioOutputManager.Shared.IncreaseSystemVolume()
                : AudioOutputManager.Shared.DecreaseSystemVolume();
        }
        RefreshDisplays();
        RequestHud(newVol, displayId, HudType.Volume);
    }

    private void HandleVolumeMuteKey()
    {
        OsdSuppressor.SuppressBriefly();
        var screen = ScreenLocator.CurrentScreenInfo();
        int displayId = screen.Index;
        int target = SettingsModel.Shared.VolumeControlTarget;

        if (target == 3)
        {
            Task.Run(async () =>
            {
                int pct = await CaryAudioController.Shared.ToggleMuteAsync();
                RunOnUi(() => TargetAudioVolume = pct);
                RequestHud(pct, displayId, HudType.Volume);
            });
            return;
        }

        if (screen.IsBuiltin || target == 1)
        {
            int vol = AudioOutputManager.Shared.ToggleSystemMute();
            RunOnUi(() => TargetAudioVolume = vol);
            RequestHud(vol, displayId, HudType.Volume);
            return;
        }

        int newVol = MonitorVolumeController.ToggleMute(displayId);
        if (target == 2) AudioOutputManager.Shared.ToggleSystemMute();
        RefreshDisplays();
        RequestHud(newVol, displayId, HudType.Volume);
    }

    private void PollHardware()
    {
        try
        {
            if (SettingsModel.Shared.VolumeControlTarget == 3)
            {
                _ = CaryAudioController.Shared.SyncStatusAsync();
            }
            foreach (var s in ScreenLocator.GetAllScreens())
            {
                BrightnessController.InitializeDisplay(s.Index);
                MonitorVolumeController.InitializeDisplay(s.Index);
            }
            RefreshDisplays();
        }
        catch (Exception ex)
        {
            ShanghaiLogger.Shared.Debug($"定时硬件轮询异常: {ex.Message}");
        }
    }

    private void RequestHud(int value, int screenIndex, HudType type)
    {
        if (!SettingsModel.Shared.ShowBrightnessHud) return;
        RunOnUi(() => HudRequested?.Invoke(value, screenIndex, type));
    }

    private void RunOnUi(Action action)
    {
        if (_uiQueue == null || _uiQueue.HasThreadAccess)
        {
            action();
            return;
        }
        _uiQueue.TryEnqueue(() => action());
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public void Dispose()
    {
        _hardwarePollTimer?.Dispose();
        OsdSuppressor.Dispose();
        KeyboardHook.Dispose();
        BrightnessController.Dispose();
        MonitorVolumeController.Dispose();
        AudioOutputManager.Shared.Dispose();
        CaryAudioController.Shared.Dispose();
    }
}
