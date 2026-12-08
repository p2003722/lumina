using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Lumina.Core;
using Lumina.Interop;
using Lumina.Models;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace Lumina.Services;

public sealed record AudioOutputDevice(
    string Id,
    string Name,
    string TransportDescription,
    bool IsDisplayAudio,
    bool CanControlSystemVolume);

public sealed class AudioOutputManager : IMMNotificationClient, IDisposable
{
    public static AudioOutputManager Shared { get; } = new();

    private readonly object _lock = new();
    private MMDeviceEnumerator? _enumerator;
    private bool _isMonitoring;

    public IReadOnlyList<AudioOutputDevice> OutputDevices { get; private set; } = Array.Empty<AudioOutputDevice>();
    public AudioOutputDevice? CurrentOutputDevice { get; private set; }

    public event Action? DevicesChanged;
    public event Action<int, AudioOutputDevice>? TargetAutoSwitched;

    private AudioOutputManager()
    {
    }

    public void StartMonitoring()
    {
        lock (_lock)
        {
            if (_isMonitoring) return;
            _isMonitoring = true;
            try
            {
                _enumerator = new MMDeviceEnumerator();
                _enumerator.RegisterEndpointNotificationCallback(this);
            }
            catch (Exception ex)
            {
                ShanghaiLogger.Shared.Error($"初始化音频设备监听失败: {ex.Message}");
            }
        }

        RefreshAndEvaluate("启动初始化扫描");
    }

    public void StopMonitoring()
    {
        lock (_lock)
        {
            if (!_isMonitoring) return;
            _isMonitoring = false;
            try
            {
                _enumerator?.UnregisterEndpointNotificationCallback(this);
                _enumerator?.Dispose();
                _enumerator = null;
            }
            catch
            {
                // Ignore cleanup exceptions
            }
        }
    }

    public void RefreshNow() => Task.Run(() => RefreshAndEvaluate("手动/配置变更触发刷新"));

    public bool SetDefaultOutputDevice(string deviceId)
    {
        bool ok = PolicyConfigClient.SetDefaultOutputDevice(deviceId);
        if (ok)
        {
            ShanghaiLogger.Shared.Info($"已切换 Windows 默认音频输出设备: {deviceId}");
            RefreshAndEvaluate("用户手动切换音频输出");
        }
        return ok;
    }

    public int GetSystemVolume()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var dev = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            if (dev.AudioEndpointVolume.Mute) return 0;
            return StepMath.Clamp((int)Math.Round(dev.AudioEndpointVolume.MasterVolumeLevelScalar * 100f), 0, 100);
        }
        catch (Exception ex)
        {
            ShanghaiLogger.Shared.Debug($"获取 Windows 系统音量失败: {ex.Message}");
            return 50;
        }
    }

    public int SetSystemVolume(int volume)
    {
        int clamped = StepMath.Clamp(volume, 0, 100);
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var dev = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            if (clamped > 0 && dev.AudioEndpointVolume.Mute)
            {
                dev.AudioEndpointVolume.Mute = false;
            }
            dev.AudioEndpointVolume.MasterVolumeLevelScalar = clamped / 100f;
            return clamped;
        }
        catch (Exception ex)
        {
            ShanghaiLogger.Shared.Error($"设置 Windows 系统音量失败: {ex.Message}");
            return clamped;
        }
    }

    public int IncreaseSystemVolume()
    {
        int current = GetSystemVolume();
        int step = SettingsModel.Shared.VolumeStep;
        int baseVol = StepMath.RoundToStep(current, step);
        int target = Math.Min(100, baseVol + step);
        return SetSystemVolume(target);
    }

    public int DecreaseSystemVolume()
    {
        int current = GetSystemVolume();
        int step = SettingsModel.Shared.VolumeStep;
        int baseVol = StepMath.RoundToStep(current, step);
        int target = Math.Max(0, baseVol - step);
        return SetSystemVolume(target);
    }

    public int ToggleSystemMute()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var dev = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            bool nextMute = !dev.AudioEndpointVolume.Mute;
            dev.AudioEndpointVolume.Mute = nextMute;
            return nextMute
                ? 0
                : StepMath.Clamp((int)Math.Round(dev.AudioEndpointVolume.MasterVolumeLevelScalar * 100f), 0, 100);
        }
        catch (Exception ex)
        {
            ShanghaiLogger.Shared.Error($"切换 Windows 静音状态失败: {ex.Message}");
            return 0;
        }
    }

    public void RefreshAndEvaluate(string reason)
    {
        var devices = FetchOutputDevices(out string? defaultId);
        var current = devices.FirstOrDefault(d => d.Id == defaultId) ?? devices.FirstOrDefault();

        OutputDevices = devices;
        CurrentOutputDevice = current;
        DevicesChanged?.Invoke();

        if (current == null) return;

        ShanghaiLogger.Shared.Info($"音频输出检测 [{reason}]: \"{current.Name}\" ({current.TransportDescription})");

        if (SettingsModel.Shared.AutoDetectAudioOutput)
        {
            ApplyAutoTarget(current);
        }
    }

    private void ApplyAutoTarget(AudioOutputDevice device)
    {
        var settings = SettingsModel.Shared;
        int newTarget;

        if (IsCaryAudioMatchedDevice(device) && !string.IsNullOrWhiteSpace(settings.CaryAudioIP))
        {
            newTarget = 3; // Cary Audio 网络播放器
        }
        else if (device.IsDisplayAudio)
        {
            newTarget = 0; // 外接显示器 (DDC)
        }
        else
        {
            newTarget = 1; // Windows 系统音量
        }

        if (settings.VolumeControlTarget != newTarget)
        {
            ShanghaiLogger.Shared.Info($"自动切换音量控制目标: {settings.VolumeControlTarget} → {newTarget} (匹配设备: {device.Name})");
            settings.VolumeControlTarget = newTarget;
        }

        TargetAutoSwitched?.Invoke(newTarget, device);
    }

    private static bool IsCaryAudioMatchedDevice(AudioOutputDevice device)
    {
        var configured = SettingsModel.Shared.CaryAudioOutputDeviceName.Trim();
        var devLower = device.Name.Trim().ToLowerInvariant();

        if (!string.IsNullOrEmpty(configured))
        {
            var targetLower = configured.ToLowerInvariant();
            return devLower == targetLower || devLower.Contains(targetLower, StringComparison.Ordinal);
        }

        return devLower.Contains("cary", StringComparison.Ordinal)
            || devLower.Contains("aios", StringComparison.Ordinal)
            || devLower.Contains("smsl", StringComparison.Ordinal);
    }

    private static List<AudioOutputDevice> FetchOutputDevices(out string? defaultId)
    {
        defaultId = null;
        var list = new List<AudioOutputDevice>();
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            try
            {
                using var def = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                defaultId = def.ID;
            }
            catch
            {
                // No default render device
            }

            foreach (var dev in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                using (dev)
                {
                    string friendly = dev.FriendlyName?.Trim() ?? "未知设备";
                    string iface = "";
                    try { iface = dev.DeviceFriendlyName?.Trim() ?? ""; } catch { }

                    var (transportDesc, isDisplay) = ClassifyTransport(dev, friendly, iface);
                    list.Add(new AudioOutputDevice(
                        dev.ID,
                        friendly,
                        transportDesc,
                        isDisplay,
                        CanControlSystemVolume: true));
                }
            }
        }
        catch (Exception ex)
        {
            ShanghaiLogger.Shared.Error($"枚举 Windows 音频设备失败: {ex.Message}");
        }
        return list;
    }

    private static (string desc, bool isDisplay) ClassifyTransport(MMDevice dev, string friendly, string iface)
    {
        string combined = $"{friendly} {iface}".ToLowerInvariant();
        if (combined.Contains("hdmi", StringComparison.Ordinal)
            || combined.Contains("displayport", StringComparison.Ordinal)
            || combined.Contains("nvidia high definition", StringComparison.Ordinal)
            || combined.Contains("amd high definition", StringComparison.Ordinal)
            || combined.Contains("display audio", StringComparison.Ordinal))
        {
            return ("HDMI/DP", true);
        }

        if (combined.Contains("bluetooth", StringComparison.Ordinal) || combined.Contains("蓝牙", StringComparison.Ordinal))
            return ("蓝牙", false);

        if (combined.Contains("usb", StringComparison.Ordinal))
            return ("USB", false);

        try
        {
            return dev.IconPath?.ToLowerInvariant() switch
            {
                var p when p != null && p.Contains("ddores.dll,-3017", StringComparison.Ordinal) => ("HDMI/DP", true),
                _ when combined.Contains("headphone", StringComparison.Ordinal) || combined.Contains("耳机", StringComparison.Ordinal) => ("耳机", false),
                _ when combined.Contains("spdif", StringComparison.Ordinal) || combined.Contains("optical", StringComparison.Ordinal) => ("数字音频", false),
                _ => ("扬声器", false)
            };
        }
        catch
        {
            return ("音频设备", false);
        }
    }

    void IMMNotificationClient.OnDeviceStateChanged(string deviceId, DeviceState newState)
        => Task.Run(() => RefreshAndEvaluate("音频设备状态变化"));

    void IMMNotificationClient.OnDeviceAdded(string pwstrDeviceId)
        => Task.Run(() => RefreshAndEvaluate("新增音频设备"));

    void IMMNotificationClient.OnDeviceRemoved(string deviceId)
        => Task.Run(() => RefreshAndEvaluate("移除音频设备"));

    void IMMNotificationClient.OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
    {
        if (flow == DataFlow.Render && role == Role.Multimedia)
        {
            Task.Run(() => RefreshAndEvaluate("默认音频输出设备变更"));
        }
    }

    void IMMNotificationClient.OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key)
    {
    }

    public void Dispose() => StopMonitoring();
}
