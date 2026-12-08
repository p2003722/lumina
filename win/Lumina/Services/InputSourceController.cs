using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Lumina.Core;
using Lumina.Models;

namespace Lumina.Services;

public readonly record struct InputSwitchResult(bool Triggered, int TargetVcp, string TargetName, string StatusMessage);

public sealed class InputSourceController
{
    private readonly Dictionary<int, int> _currentInputIndex = new();
    private readonly Dictionary<int, DateTime> _lastSwitchTime = new();
    private readonly object _lock = new();

    public static int ChooseNextInputIndex(int? hardwareActiveVcp, int lastMemoryIndex, int sourceA, int sourceB)
        => InputSourcePresets.ChooseNextInputIndex(hardwareActiveVcp, lastMemoryIndex, sourceA, sourceB);

    public InputSwitchResult SwitchInput(int displayId)
    {
        var screen = ScreenLocator.GetScreenByIndex(displayId);
        if (screen == null) return new InputSwitchResult(false, 0, "", "未找到显示器");

        if (screen.IsBuiltin)
        {
            ShanghaiLogger.Shared.Info($"显示器 {displayId} 为内置屏幕，不支持 DDC 输入源切换，已跳过。");
            return new InputSwitchResult(false, 0, "", "内置屏幕不支持切换");
        }

        byte inputVcpCode = StepMath.ParseVcpCode(SettingsModel.Shared.InputVcpParam, 0x60);
        lock (_lock)
        {
            var cooldown = TimeSpan.FromMilliseconds(SettingsModel.Shared.InputSwitchCooldown);
            if (_lastSwitchTime.TryGetValue(displayId, out var last) && (DateTime.UtcNow - last) < cooldown)
            {
                ShanghaiLogger.Shared.Info($"输入源切换冷却中（{cooldown.TotalMilliseconds:F0}ms），忽略本次请求。");
                return new InputSwitchResult(false, 0, "", "切换冷却中");
            }
        }

        // Read actual active VCP 0x60 BEFORE switching so we never re-send the already active port,
        // and never read immediately AFTER switching (avoiding I2C stall / OSD Auto-Select revert).
        bool hasHw = DdcCiService.TryGetInputSource(screen.HMonitor, inputVcpCode, out int hwActive, out int rawCur);
        if (hasHw)
        {
            ShanghaiLogger.Shared.Info($"读取当前硬件输入源: Display {displayId} VCP 0x{inputVcpCode:X2} = {hwActive} (0x{hwActive:X2}, raw=0x{rawCur:X4})");
        }

        int targetVcp;
        string targetName;
        lock (_lock)
        {
            var cooldown = TimeSpan.FromMilliseconds(SettingsModel.Shared.InputSwitchCooldown);
            if (_lastSwitchTime.TryGetValue(displayId, out var last) && (DateTime.UtcNow - last) < cooldown)
            {
                return new InputSwitchResult(false, 0, "", "切换冷却中");
            }
            _lastSwitchTime[displayId] = DateTime.UtcNow;

            var sources = new[] { SettingsModel.Shared.InputSourceA, SettingsModel.Shared.InputSourceB };
            var names = new[] { SettingsModel.Shared.InputSourceAName, SettingsModel.Shared.InputSourceBName };

            int curIdx = _currentInputIndex.GetValueOrDefault(displayId, 0);
            int nextIdx = ChooseNextInputIndex(hasHw ? hwActive : null, curIdx, sources[0], sources[1]);
            _currentInputIndex[displayId] = nextIdx;

            targetVcp = sources[nextIdx];
            targetName = string.IsNullOrWhiteSpace(names[nextIdx])
                ? InputSourcePresets.GetShortName(targetVcp)
                : names[nextIdx];
        }

        ShanghaiLogger.Shared.Info($"切换输入源: Display {displayId} → {targetName} (VCP={targetVcp} / 0x{targetVcp:X2})");
        DispatchDdcSwitch(screen.HMonitor, displayId, inputVcpCode, targetVcp);
        return new InputSwitchResult(true, targetVcp, targetName, $"{targetName} (VCP {targetVcp} / 0x{targetVcp:X2})");
    }

    public InputSwitchResult SwitchInputAll(int baseDisplayId)
    {
        var externalScreens = ScreenLocator.GetAllScreens().Where(s => !s.IsBuiltin).ToList();
        if (externalScreens.Count == 0)
        {
            ShanghaiLogger.Shared.Info("未检测到支持 DDC 输入源切换的外接显示器。");
            return new InputSwitchResult(false, 0, "", "无外接显示器");
        }

        var reference = externalScreens.FirstOrDefault(s => s.Index == baseDisplayId) ?? externalScreens[0];
        byte inputVcpCode = StepMath.ParseVcpCode(SettingsModel.Shared.InputVcpParam, 0x60);

        lock (_lock)
        {
            var cooldown = TimeSpan.FromMilliseconds(SettingsModel.Shared.InputSwitchCooldown);
            if (_lastSwitchTime.TryGetValue(reference.Index, out var last) && (DateTime.UtcNow - last) < cooldown)
            {
                ShanghaiLogger.Shared.Info("双屏同步输入源切换冷却中，忽略本次请求。");
                return new InputSwitchResult(false, 0, "", "切换冷却中");
            }
        }

        bool hasHw = DdcCiService.TryGetInputSource(reference.HMonitor, inputVcpCode, out int hwActive, out int rawCur);
        if (hasHw)
        {
            ShanghaiLogger.Shared.Info($"读取当前硬件输入源: Display {reference.Index} VCP 0x{inputVcpCode:X2} = {hwActive} (0x{hwActive:X2}, raw=0x{rawCur:X4})");
        }

        int targetVcp;
        string targetName;
        lock (_lock)
        {
            var cooldown = TimeSpan.FromMilliseconds(SettingsModel.Shared.InputSwitchCooldown);
            if (_lastSwitchTime.TryGetValue(reference.Index, out var last) && (DateTime.UtcNow - last) < cooldown)
            {
                return new InputSwitchResult(false, 0, "", "切换冷却中");
            }

            var sources = new[] { SettingsModel.Shared.InputSourceA, SettingsModel.Shared.InputSourceB };
            var names = new[] { SettingsModel.Shared.InputSourceAName, SettingsModel.Shared.InputSourceBName };

            int curIdx = _currentInputIndex.GetValueOrDefault(reference.Index, 0);
            int nextIdx = ChooseNextInputIndex(hasHw ? hwActive : null, curIdx, sources[0], sources[1]);
            targetVcp = sources[nextIdx];
            targetName = string.IsNullOrWhiteSpace(names[nextIdx])
                ? InputSourcePresets.GetShortName(targetVcp)
                : names[nextIdx];

            var now = DateTime.UtcNow;
            foreach (var s in externalScreens)
            {
                _lastSwitchTime[s.Index] = now;
                _currentInputIndex[s.Index] = nextIdx;
            }
        }

        ShanghaiLogger.Shared.Info($"同步切换输入源: 全部外接显示器 → {targetName} (VCP={targetVcp} / 0x{targetVcp:X2})");
        foreach (var s in externalScreens)
        {
            DispatchDdcSwitch(s.HMonitor, s.Index, inputVcpCode, targetVcp);
        }
        return new InputSwitchResult(true, targetVcp, targetName, $"{targetName} (VCP {targetVcp} / 0x{targetVcp:X2})");
    }

    public InputSwitchResult SwitchToExplicit(int displayId, int targetVcp, string targetName, bool syncAll)
    {
        var externalScreens = ScreenLocator.GetAllScreens().Where(s => !s.IsBuiltin).ToList();
        if (externalScreens.Count == 0)
        {
            return new InputSwitchResult(false, 0, "", "无外接显示器");
        }

        var targets = syncAll
            ? externalScreens
            : new List<ScreenInfo> { externalScreens.FirstOrDefault(s => s.Index == displayId) ?? externalScreens[0] };

        string cleanName = string.IsNullOrWhiteSpace(targetName)
            ? InputSourcePresets.GetShortName(targetVcp)
            : targetName.Trim();

        lock (_lock)
        {
            var now = DateTime.UtcNow;
            foreach (var s in targets)
            {
                _lastSwitchTime[s.Index] = now;
                if (targetVcp == SettingsModel.Shared.InputSourceA)
                {
                    _currentInputIndex[s.Index] = 0;
                }
                else if (targetVcp == SettingsModel.Shared.InputSourceB)
                {
                    _currentInputIndex[s.Index] = 1;
                }
            }
        }

        byte inputVcpCode = StepMath.ParseVcpCode(SettingsModel.Shared.InputVcpParam, 0x60);
        ShanghaiLogger.Shared.Info($"指定切换输入源{(syncAll ? "(全屏同步)" : $" Display {targets[0].Index}")} → {cleanName} (VCP={targetVcp} / 0x{targetVcp:X2})");
        foreach (var s in targets)
        {
            DispatchDdcSwitch(s.HMonitor, s.Index, inputVcpCode, targetVcp);
        }
        return new InputSwitchResult(true, targetVcp, cleanName, $"{cleanName} (VCP {targetVcp} / 0x{targetVcp:X2})");
    }

    private static void DispatchDdcSwitch(IntPtr hMonitor, int displayId, byte inputVcpCode, int vcpValue)
    {
        Task.Run(() =>
        {
            if (DdcCiService.SetVcpFeature(hMonitor, inputVcpCode, (uint)vcpValue))
            {
                ShanghaiLogger.Shared.Info($"输入源切换指令已发送: Display {displayId} (0x{inputVcpCode:X2}) → {vcpValue} (0x{vcpValue:X2})");
            }
            else
            {
                ShanghaiLogger.Shared.Error($"输入源切换失败: Display {displayId} (0x{inputVcpCode:X2}) → {vcpValue}");
            }
        });
    }
}
