using System;
using System.Collections.Generic;
using Lumina.Core;
using Lumina.Models;

namespace Lumina.Services;

public sealed class BrightnessController : IDisposable
{
    private readonly Dictionary<int, int> _brightnessCache = new();
    private readonly HashSet<int> _initializedDisplays = new();
    private readonly object _stateLock = new();
    private readonly ThrottleEngine _throttle;

    public BrightnessController()
    {
        _throttle = new ThrottleEngine(
            () => TimeSpan.FromMilliseconds(Math.Max(20, SettingsModel.Shared.ThrottleDelay)),
            WriteBrightnessToHardware);
    }

    public int IncreaseBrightness(int displayId)
    {
        lock (_stateLock)
        {
            EnsureInitialized(displayId);
            int current = _brightnessCache.GetValueOrDefault(displayId, 50);
            int step = SettingsModel.Shared.BrightnessStep;
            int baseVal = StepMath.RoundToStep(current, step);
            int target = Math.Min(baseVal + step, SettingsModel.Shared.BrightnessMax);
            _brightnessCache[displayId] = target;
            ShanghaiLogger.Shared.Info($"亮度调节: 显示器 {displayId} | {current} → (base: {baseVal}) → {target}");
            _throttle.Enqueue(displayId, target);
            return target;
        }
    }

    public int DecreaseBrightness(int displayId)
    {
        lock (_stateLock)
        {
            EnsureInitialized(displayId);
            int current = _brightnessCache.GetValueOrDefault(displayId, 50);
            int step = SettingsModel.Shared.BrightnessStep;
            int baseVal = StepMath.RoundToStep(current, step);
            int target = Math.Max(baseVal - step, SettingsModel.Shared.BrightnessMin);
            _brightnessCache[displayId] = target;
            ShanghaiLogger.Shared.Info($"亮度调节: 显示器 {displayId} | {current} → (base: {baseVal}) → {target}");
            _throttle.Enqueue(displayId, target);
            return target;
        }
    }

    public int SetBrightness(int displayId, int brightness)
    {
        lock (_stateLock)
        {
            EnsureInitialized(displayId);
            int target = StepMath.Clamp(brightness, SettingsModel.Shared.BrightnessMin, SettingsModel.Shared.BrightnessMax);
            _brightnessCache[displayId] = target;
            ShanghaiLogger.Shared.Info($"亮度设置: 显示器 {displayId} → {target}");
            _throttle.Enqueue(displayId, target);
            return target;
        }
    }

    public int CurrentBrightness(int displayId)
    {
        lock (_stateLock)
        {
            return _brightnessCache.GetValueOrDefault(displayId, 50);
        }
    }

    public int InitializeDisplay(int displayId)
    {
        lock (_stateLock)
        {
            EnsureInitialized(displayId);
            return _brightnessCache.GetValueOrDefault(displayId, 50);
        }
    }

    public int ForceReadFromHardware(int displayId)
    {
        int value = ReadFromHardware(displayId);
        lock (_stateLock)
        {
            _brightnessCache[displayId] = value;
            _initializedDisplays.Add(displayId);
        }
        return value;
    }

    private void EnsureInitialized(int displayId)
    {
        if (_initializedDisplays.Contains(displayId)) return;
        _initializedDisplays.Add(displayId);
        _brightnessCache[displayId] = ReadFromHardware(displayId);
    }

    private static int ReadFromHardware(int displayId)
    {
        var screen = ScreenLocator.GetScreenByIndex(displayId);
        if (screen == null) return 50;

        if (screen.IsBuiltin && WmiBrightnessService.TryGetBrightness(out int wmiVal))
        {
            return StepMath.Clamp(wmiVal, SettingsModel.Shared.BrightnessMin, SettingsModel.Shared.BrightnessMax);
        }

        byte vcp = StepMath.ParseVcpCode(SettingsModel.Shared.BrightnessVcpParam, 0x10);
        if (DdcCiService.TryGetNormalizedPercentage(screen.HMonitor, vcp, out int ddcVal))
        {
            return StepMath.Clamp(ddcVal, SettingsModel.Shared.BrightnessMin, SettingsModel.Shared.BrightnessMax);
        }

        return 50;
    }

    private static void WriteBrightnessToHardware(int displayId, int brightness)
    {
        var screen = ScreenLocator.GetScreenByIndex(displayId);
        if (screen == null) return;

        if (screen.IsBuiltin)
        {
            if (WmiBrightnessService.SetBrightness(brightness))
            {
                ShanghaiLogger.Shared.Info($"内置屏幕背光写入成功: {brightness}%");
            }
            return;
        }

        byte vcp = StepMath.ParseVcpCode(SettingsModel.Shared.BrightnessVcpParam, 0x10);
        if (DdcCiService.SetNormalizedPercentage(screen.HMonitor, vcp, brightness))
        {
            ShanghaiLogger.Shared.Info($"DDC/CI 亮度写入成功: Display {displayId} (0x{vcp:X2}) → {brightness}%");
        }
    }

    public void Dispose() => _throttle.Dispose();
}
