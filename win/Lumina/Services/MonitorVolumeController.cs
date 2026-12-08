using System;
using System.Collections.Generic;
using Lumina.Core;
using Lumina.Models;

namespace Lumina.Services;

public sealed class MonitorVolumeController : IDisposable
{
    private readonly Dictionary<int, int> _volumeCache = new();
    private readonly Dictionary<int, int> _preMuteVolumeCache = new();
    private readonly HashSet<int> _initializedDisplays = new();
    private readonly object _stateLock = new();
    private readonly ThrottleEngine _throttle;

    public MonitorVolumeController()
    {
        _throttle = new ThrottleEngine(
            () => TimeSpan.FromMilliseconds(Math.Max(20, SettingsModel.Shared.ThrottleDelay)),
            WriteVolumeToHardware);
    }

    public int IncreaseVolume(int displayId)
    {
        lock (_stateLock)
        {
            EnsureInitialized(displayId);
            int current = _volumeCache.GetValueOrDefault(displayId, 50);
            int step = SettingsModel.Shared.VolumeStep;
            int baseVal = StepMath.RoundToStep(current, step);
            int target = Math.Min(baseVal + step, 100);
            _volumeCache[displayId] = target;
            _preMuteVolumeCache[displayId] = target;
            ShanghaiLogger.Shared.Info($"DDC 音量调节: Display {displayId} | {current} → {target}");
            _throttle.Enqueue(displayId, target);
            return target;
        }
    }

    public int DecreaseVolume(int displayId)
    {
        lock (_stateLock)
        {
            EnsureInitialized(displayId);
            int current = _volumeCache.GetValueOrDefault(displayId, 50);
            int step = SettingsModel.Shared.VolumeStep;
            int baseVal = StepMath.RoundToStep(current, step);
            int target = Math.Max(baseVal - step, 0);
            _volumeCache[displayId] = target;
            _preMuteVolumeCache[displayId] = target;
            ShanghaiLogger.Shared.Info($"DDC 音量调节: Display {displayId} | {current} → {target}");
            _throttle.Enqueue(displayId, target);
            return target;
        }
    }

    public int SetVolume(int displayId, int volume)
    {
        lock (_stateLock)
        {
            EnsureInitialized(displayId);
            int target = StepMath.Clamp(volume, 0, 100);
            _volumeCache[displayId] = target;
            _preMuteVolumeCache[displayId] = target;
            ShanghaiLogger.Shared.Info($"DDC 音量设置: Display {displayId} → {target}");
            _throttle.Enqueue(displayId, target);
            return target;
        }
    }

    public int ToggleMute(int displayId)
    {
        lock (_stateLock)
        {
            EnsureInitialized(displayId);
            int current = _volumeCache.GetValueOrDefault(displayId, 50);
            if (current > 0)
            {
                _preMuteVolumeCache[displayId] = current;
                _volumeCache[displayId] = 0;
                ShanghaiLogger.Shared.Info($"DDC 静音: Display {displayId} | {current} → 0");
                _throttle.Enqueue(displayId, 0);
                return 0;
            }

            int saved = _preMuteVolumeCache.GetValueOrDefault(displayId, 50);
            int restore = saved > 0 ? saved : 10;
            _volumeCache[displayId] = restore;
            ShanghaiLogger.Shared.Info($"DDC 取消静音: Display {displayId} | 0 → {restore}");
            _throttle.Enqueue(displayId, restore);
            return restore;
        }
    }

    public int CurrentVolume(int displayId)
    {
        lock (_stateLock)
        {
            return _volumeCache.GetValueOrDefault(displayId, 50);
        }
    }

    public int InitializeDisplay(int displayId)
    {
        lock (_stateLock)
        {
            EnsureInitialized(displayId);
            return _volumeCache.GetValueOrDefault(displayId, 50);
        }
    }

    public int ForceReadFromHardware(int displayId)
    {
        int val = ReadFromHardware(displayId);
        lock (_stateLock)
        {
            _volumeCache[displayId] = val;
            _initializedDisplays.Add(displayId);
        }
        return val;
    }

    private void EnsureInitialized(int displayId)
    {
        if (_initializedDisplays.Contains(displayId)) return;
        _initializedDisplays.Add(displayId);
        int val = ReadFromHardware(displayId);
        _volumeCache[displayId] = val;
        _preMuteVolumeCache[displayId] = val;
    }

    private static int ReadFromHardware(int displayId)
    {
        var screen = ScreenLocator.GetScreenByIndex(displayId);
        if (screen == null || screen.IsBuiltin) return 50;

        if (DdcCiService.TryGetNormalizedPercentage(screen.HMonitor, 0x62, out int val))
        {
            return val;
        }
        return 50;
    }

    private static void WriteVolumeToHardware(int displayId, int volume)
    {
        var screen = ScreenLocator.GetScreenByIndex(displayId);
        if (screen == null || screen.IsBuiltin) return;

        if (DdcCiService.SetNormalizedPercentage(screen.HMonitor, 0x62, volume))
        {
            ShanghaiLogger.Shared.Info($"DDC/CI 音量写入成功: Display {displayId} → {volume}%");
        }
    }

    public void Dispose() => _throttle.Dispose();
}
