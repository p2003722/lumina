using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Lumina.Core;
using Lumina.Interop;
using Lumina.Models;

namespace Lumina.Services;

public sealed unsafe class KeyboardHookService : IDisposable
{
    private const string RawInputWindowClass = "LuminaRawInputConsumerSinkWnd";
    private const int RepeatInitialDelayMs = 380;
    private const int RepeatIntervalMs = 75;
    private const int MaxRepeatTicks = 55;
    private static readonly UIntPtr LuminaSelfInjectedTag = new(0x4C554D49);

    private readonly record struct DeviceReportKey(IntPtr Device, byte ReportId);

    private sealed class CachedHidDevice
    {
        public IntPtr PreparsedData;
        public Win32Native.HIDP_CAPS Caps;
    }

    private IntPtr _hookHandle = IntPtr.Zero;
    private Win32Native.LowLevelKeyboardProc? _hookDelegate;

    private IntPtr _rawInputHwnd = IntPtr.Zero;
    private bool _rawInputClassRegistered;
    private bool _rawInputRegistered;
    private Win32Native.WndProcDelegate? _rawInputWndProc;

    private readonly object _hidStateLock = new();
    private readonly Dictionary<IntPtr, CachedHidDevice> _hidDeviceCache = new();
    private readonly Dictionary<DeviceReportKey, HashSet<ushort>> _pressedConsumerUsages = new();
    private readonly long[] _lastVkHandledTick = new long[256];
    private readonly object _repeatLock = new();
    private Timer? _hidRepeatTimer;
    private ushort _repeatingUsage;
    private Action? _repeatingAction;
    private int _repeatTicks;

    public bool IsActive => _hookHandle != IntPtr.Zero || _rawInputRegistered;
    public bool IsRawInputActive => _rawInputRegistered;

    public event Action? BrightnessDownPressed;
    public event Action? BrightnessUpPressed;
    public event Action? InputSwitchPressed;
    public event Action? VolumeUpPressed;
    public event Action? VolumeDownPressed;
    public event Action? VolumeMutePressed;
    public event Action<KeyBinding>? KeyCaptured;

    public bool Start()
    {
        bool hookOk = _hookHandle != IntPtr.Zero;
        if (!hookOk)
        {
            _hookDelegate = HookCallback;
            using var proc = Process.GetCurrentProcess();
            using var mod = proc.MainModule;
            IntPtr hMod = mod != null ? Win32Native.GetModuleHandleW(mod.ModuleName) : IntPtr.Zero;

            _hookHandle = Win32Native.SetWindowsHookExW(Win32Native.WH_KEYBOARD_LL, _hookDelegate, hMod, 0);
            if (_hookHandle == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                ShanghaiLogger.Shared.Error($"WH_KEYBOARD_LL 安装失败 (Win32={err})");
            }
            else
            {
                hookOk = true;
                ShanghaiLogger.Shared.Info("Win32 全局低级键盘钩子 (WH_KEYBOARD_LL) 已启动。");
            }
        }

        bool rawOk = StartRawInputConsumerSink();
        return hookOk || rawOk;
    }

    public void Stop()
    {
        StopRepeatTimer();
        StopRawInputConsumerSink();

        if (_hookHandle != IntPtr.Zero)
        {
            Win32Native.UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
            ShanghaiLogger.Shared.Info("Win32 全局低级键盘钩子已卸载。");
        }
    }

    private bool StartRawInputConsumerSink()
    {
        if (_rawInputRegistered && _rawInputHwnd != IntPtr.Zero) return true;

        try
        {
            _rawInputWndProc ??= RawInputWndProc;
            IntPtr hInstance = Win32Native.GetModuleHandleW(null);

            if (!_rawInputClassRegistered)
            {
                fixed (char* clsPtr = RawInputWindowClass)
                {
                    var wc = new Win32Native.WNDCLASSEXW
                    {
                        cbSize = (uint)Marshal.SizeOf<Win32Native.WNDCLASSEXW>(),
                        lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_rawInputWndProc),
                        hInstance = hInstance,
                        lpszClassName = clsPtr
                    };
                    if (Win32Native.RegisterClassExW(ref wc) != 0)
                    {
                        _rawInputClassRegistered = true;
                    }
                }
            }

            if (_rawInputHwnd == IntPtr.Zero)
            {
                _rawInputHwnd = Win32Native.CreateWindowExW(
                    0,
                    RawInputWindowClass,
                    "LuminaRawInputSink",
                    0,
                    0, 0, 0, 0,
                    Win32Native.HWND_MESSAGE,
                    IntPtr.Zero,
                    hInstance,
                    IntPtr.Zero);
            }

            if (_rawInputHwnd == IntPtr.Zero)
            {
                ShanghaiLogger.Shared.Warning($"创建 Raw Input HID 监听窗口失败 (Win32={Marshal.GetLastWin32Error()})");
                return false;
            }

            var rid = new[]
            {
                new Win32Native.RAWINPUTDEVICE
                {
                    usUsagePage = Win32Native.HID_USAGE_PAGE_CONSUMER,
                    usUsage = Win32Native.HID_USAGE_CONSUMER_CONTROL,
                    dwFlags = Win32Native.RIDEV_INPUTSINK | Win32Native.RIDEV_DEVNOTIFY,
                    hwndTarget = _rawInputHwnd
                }
            };

            if (!Win32Native.RegisterRawInputDevices(rid, 1, (uint)Marshal.SizeOf<Win32Native.RAWINPUTDEVICE>()))
            {
                ShanghaiLogger.Shared.Warning($"注册 HID Consumer Control (0x0C) 后台监听失败 (Win32={Marshal.GetLastWin32Error()})");
                return false;
            }

            _rawInputRegistered = true;
            ShanghaiLogger.Shared.Info("Win32 Raw Input HID Consumer (0x0C) 全局后台监听已启动。");
            return true;
        }
        catch (Exception ex)
        {
            ShanghaiLogger.Shared.Warning($"初始化 Raw Input HID 监听异常: {ex.Message}");
            return false;
        }
    }

    private void StopRawInputConsumerSink()
    {
        if (_rawInputRegistered)
        {
            try
            {
                var remove = new[]
                {
                    new Win32Native.RAWINPUTDEVICE
                    {
                        usUsagePage = Win32Native.HID_USAGE_PAGE_CONSUMER,
                        usUsage = Win32Native.HID_USAGE_CONSUMER_CONTROL,
                        dwFlags = Win32Native.RIDEV_REMOVE,
                        hwndTarget = IntPtr.Zero
                    }
                };
                Win32Native.RegisterRawInputDevices(remove, 1, (uint)Marshal.SizeOf<Win32Native.RAWINPUTDEVICE>());
            }
            catch
            {
                // Ignore cleanup failure
            }
            _rawInputRegistered = false;
            ShanghaiLogger.Shared.Info("Win32 Raw Input HID Consumer 监听已注销。");
        }

        if (_rawInputHwnd != IntPtr.Zero)
        {
            Win32Native.DestroyWindow(_rawInputHwnd);
            _rawInputHwnd = IntPtr.Zero;
        }

        if (_rawInputClassRegistered)
        {
            Win32Native.UnregisterClassW(RawInputWindowClass, Win32Native.GetModuleHandleW(null));
            _rawInputClassRegistered = false;
        }

        ClearHidCache();
        lock (_hidStateLock)
        {
            _pressedConsumerUsages.Clear();
        }
    }

    private IntPtr RawInputWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == Win32Native.WM_INPUT)
        {
            try
            {
                ProcessRawInputMessage(lParam);
            }
            catch (Exception ex)
            {
                ShanghaiLogger.Shared.Debug($"WM_INPUT HID 解析异常: {ex.Message}");
            }
            return IntPtr.Zero;
        }

        if (msg == Win32Native.WM_INPUT_DEVICE_CHANGE)
        {
            InvalidateHidDevice(lParam);
            return IntPtr.Zero;
        }

        return Win32Native.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private void ProcessRawInputMessage(IntPtr hRawInput)
    {
        uint headerSize = (uint)Marshal.SizeOf<Win32Native.RAWINPUTHEADER>();
        uint totalSize = 0;
        if (Win32Native.GetRawInputData(hRawInput, Win32Native.RID_INPUT, IntPtr.Zero, ref totalSize, headerSize) != 0 || totalSize <= headerSize)
        {
            return;
        }

        IntPtr pData = Marshal.AllocHGlobal((int)totalSize);
        try
        {
            uint read = Win32Native.GetRawInputData(hRawInput, Win32Native.RID_INPUT, pData, ref totalSize, headerSize);
            if (read != totalSize || read < headerSize + 8)
            {
                return;
            }

            var header = Marshal.PtrToStructure<Win32Native.RAWINPUTHEADER>(pData);
            if (header.dwType != Win32Native.RIM_TYPEHID || header.hDevice == IntPtr.Zero)
            {
                return;
            }

            uint dwSizeHid = *(uint*)((byte*)pData + headerSize);
            uint dwCount = *(uint*)((byte*)pData + headerSize + 4);
            if (dwSizeHid == 0 || dwCount == 0 || headerSize + 8 + (ulong)dwSizeHid * dwCount > read)
            {
                return;
            }

            if (!TryGetOrCacheHidDevice(header.hDevice, out var cached) || cached == null)
            {
                return;
            }

            if (cached.Caps.UsagePage != Win32Native.HID_USAGE_PAGE_CONSUMER)
            {
                return;
            }

            int reportLen = Math.Max((int)dwSizeHid, cached.Caps.InputReportByteLength);
            var reportBuf = new byte[reportLen];
            var usageBuf = new ushort[16];
            byte* baseRaw = (byte*)pData + headerSize + 8;

            for (uint i = 0; i < dwCount; i++)
            {
                Array.Clear(reportBuf, 0, reportBuf.Length);
                Marshal.Copy((IntPtr)(baseRaw + i * dwSizeHid), reportBuf, 0, (int)dwSizeHid);

                byte reportId = reportBuf[0];
                uint usageLen = (uint)usageBuf.Length;
                int st = Win32Native.HidP_GetUsages(
                    Win32Native.HidP_Input,
                    Win32Native.HID_USAGE_PAGE_CONSUMER,
                    0,
                    usageBuf,
                    ref usageLen,
                    cached.PreparsedData,
                    reportBuf,
                    (uint)reportBuf.Length);

                var activeNow = new HashSet<ushort>();
                if (st == Win32Native.HIDP_STATUS_SUCCESS)
                {
                    for (int uIdx = 0; uIdx < usageLen; uIdx++)
                    {
                        ushort u = usageBuf[uIdx];
                        if (u != 0) activeNow.Add(u);
                    }
                }
                else if (cached.Caps.NumberInputButtonCaps == 0 && dwSizeHid is 2 or 3)
                {
                    ushort rawUsage = dwSizeHid == 3
                        ? (ushort)(reportBuf[1] | (reportBuf[2] << 8))
                        : (ushort)(reportBuf[0] | (reportBuf[1] << 8));
                    if (rawUsage != 0) activeNow.Add(rawUsage);
                }
                else
                {
                    continue;
                }

                var released = new List<ushort>();
                var pressed = new List<ushort>();
                lock (_hidStateLock)
                {
                    var key = new DeviceReportKey(header.hDevice, reportId);
                    if (!_pressedConsumerUsages.TryGetValue(key, out var prevSet))
                    {
                        prevSet = new HashSet<ushort>();
                        _pressedConsumerUsages[key] = prevSet;
                    }

                    foreach (ushort oldUsage in prevSet)
                    {
                        if (!activeNow.Contains(oldUsage))
                        {
                            released.Add(oldUsage);
                        }
                    }

                    foreach (ushort newUsage in activeNow)
                    {
                        if (!prevSet.Contains(newUsage))
                        {
                            pressed.Add(newUsage);
                        }
                    }

                    prevSet.Clear();
                    foreach (ushort u in activeNow)
                    {
                        prevSet.Add(u);
                    }
                }

                foreach (ushort oldUsage in released)
                {
                    HandleConsumerUsageUp(oldUsage);
                }

                foreach (ushort newUsage in pressed)
                {
                    HandleConsumerUsageDown(newUsage);
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(pData);
        }
    }

    private bool TryGetOrCacheHidDevice(IntPtr hDevice, out CachedHidDevice? cached)
    {
        lock (_hidStateLock)
        {
            if (_hidDeviceCache.TryGetValue(hDevice, out cached))
            {
                return cached.PreparsedData != IntPtr.Zero;
            }
        }

        uint ppSize = 0;
        Win32Native.GetRawInputDeviceInfoW(hDevice, Win32Native.RIDI_PREPARSEDDATA, IntPtr.Zero, ref ppSize);
        if (ppSize == 0)
        {
            cached = null;
            return false;
        }

        IntPtr pp = Marshal.AllocHGlobal((int)ppSize);
        bool keepAllocated = false;
        try
        {
            if (Win32Native.GetRawInputDeviceInfoW(hDevice, Win32Native.RIDI_PREPARSEDDATA, pp, ref ppSize) == unchecked((uint)-1))
            {
                cached = null;
                return false;
            }

            if (Win32Native.HidP_GetCaps(pp, out var caps) < 0)
            {
                cached = null;
                return false;
            }

            lock (_hidStateLock)
            {
                if (_hidDeviceCache.TryGetValue(hDevice, out cached) && cached.PreparsedData != IntPtr.Zero)
                {
                    return true;
                }

                cached = new CachedHidDevice { PreparsedData = pp, Caps = caps };
                _hidDeviceCache[hDevice] = cached;
                keepAllocated = true;
                return true;
            }
        }
        finally
        {
            if (!keepAllocated)
            {
                Marshal.FreeHGlobal(pp);
            }
        }
    }

    private void ClearHidCache()
    {
        lock (_hidStateLock)
        {
            foreach (var item in _hidDeviceCache.Values)
            {
                if (item.PreparsedData != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(item.PreparsedData);
                    item.PreparsedData = IntPtr.Zero;
                }
            }
            _hidDeviceCache.Clear();
        }
    }

    private void InvalidateHidDevice(IntPtr hDevice)
    {
        if (hDevice == IntPtr.Zero) return;

        var releasedUsages = new List<ushort>();
        lock (_hidStateLock)
        {
            if (_hidDeviceCache.Remove(hDevice, out var cached) && cached.PreparsedData != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(cached.PreparsedData);
                cached.PreparsedData = IntPtr.Zero;
            }

            var staleKeys = new List<DeviceReportKey>();
            foreach (var kv in _pressedConsumerUsages)
            {
                if (kv.Key.Device == hDevice)
                {
                    staleKeys.Add(kv.Key);
                    releasedUsages.AddRange(kv.Value);
                }
            }
            foreach (var k in staleKeys)
            {
                _pressedConsumerUsages.Remove(k);
            }
        }

        foreach (ushort u in releasedUsages)
        {
            HandleConsumerUsageUp(u);
        }
    }

    private bool IsUsageCurrentlyPressed(ushort usage)
    {
        lock (_hidStateLock)
        {
            foreach (var set in _pressedConsumerUsages.Values)
            {
                if (set.Contains(usage)) return true;
            }
        }
        return false;
    }

    private void MarkVkHandled(int vk)
    {
        if ((uint)vk < (uint)_lastVkHandledTick.Length)
        {
            Volatile.Write(ref _lastVkHandledTick[vk], Environment.TickCount64);
        }
    }

    private bool WasVkHandledRecently(int vk, long withinMs)
    {
        if ((uint)vk >= (uint)_lastVkHandledTick.Length) return false;
        long last = Volatile.Read(ref _lastVkHandledTick[vk]);
        return last > 0 && (Environment.TickCount64 - last) <= withinMs;
    }

    private void HandleConsumerUsageDown(ushort usage)
    {
        if (SettingsModel.Shared.DebugMode)
        {
            ShanghaiLogger.Shared.Debug($"HID Consumer 按下: usage=0x{usage:X4}");
        }

        int mappedVk = KeyBinding.TryMapConsumerUsageToVirtualKey(usage);
        if (mappedVk <= 0)
        {
            DispatchConsumerUsage(usage, mappedVk: -1);
            return;
        }

        if (WasVkHandledRecently(mappedVk, 75))
        {
            return;
        }

        _ = Task.Delay(25).ContinueWith(_ =>
        {
            if (!WasVkHandledRecently(mappedVk, 95))
            {
                DispatchConsumerUsage(usage, mappedVk);
            }
        }, TaskScheduler.Default);
    }

    private void DispatchConsumerUsage(ushort usage, int mappedVk)
    {
        var settings = SettingsModel.Shared;

        if (settings.IsRecordingKey)
        {
            StopRepeatTimer();
            var captured = mappedVk > 0
                ? new KeyBinding
                {
                    VirtualKey = mappedVk,
                    ScanCode = 0,
                    HidConsumerUsage = 0
                }
                : new KeyBinding
                {
                    VirtualKey = -1,
                    ScanCode = 0,
                    HidConsumerUsage = usage
                };
            ThreadPool.QueueUserWorkItem(_ => KeyCaptured?.Invoke(captured));
            return;
        }

        if (settings.InterceptBrightness && settings.KeyBrightnessDown.MatchesHidConsumer(usage))
        {
            TriggerConsumerAction(usage, BrightnessDownPressed, repeatable: true);
            return;
        }
        if (settings.InterceptBrightness && settings.KeyBrightnessUp.MatchesHidConsumer(usage))
        {
            TriggerConsumerAction(usage, BrightnessUpPressed, repeatable: true);
            return;
        }
        if (settings.InterceptInputSwitch && settings.KeyInputSwitch.MatchesHidConsumer(usage))
        {
            TriggerConsumerAction(usage, InputSwitchPressed, repeatable: false);
            return;
        }
        if (settings.InterceptVolume && settings.KeyVolumeUp.MatchesHidConsumer(usage))
        {
            TriggerConsumerAction(usage, VolumeUpPressed, repeatable: true);
            return;
        }
        if (settings.InterceptVolume && settings.KeyVolumeDown.MatchesHidConsumer(usage))
        {
            TriggerConsumerAction(usage, VolumeDownPressed, repeatable: true);
            return;
        }
        if (settings.InterceptVolume && settings.KeyVolumeMute.MatchesHidConsumer(usage))
        {
            TriggerConsumerAction(usage, VolumeMutePressed, repeatable: false);
            return;
        }

        // Built-in fallback for physical hardware brightness keys (HID 0x6F / 0x70)
        // so they continue working even if the user kept a secondary VK shortcut bound.
        if (settings.InterceptBrightness && usage == KeyBinding.HidUsageBrightnessUp)
        {
            TriggerConsumerAction(usage, BrightnessUpPressed, repeatable: true);
        }
        else if (settings.InterceptBrightness && usage == KeyBinding.HidUsageBrightnessDown)
        {
            TriggerConsumerAction(usage, BrightnessDownPressed, repeatable: true);
        }
    }

    private void HandleConsumerUsageUp(ushort usage)
    {
        lock (_repeatLock)
        {
            if (_repeatingUsage == usage)
            {
                StopRepeatTimerLocked();
            }
        }
    }

    private void TriggerConsumerAction(ushort usage, Action? action, bool repeatable)
    {
        if (action == null) return;
        DispatchAction(action);

        lock (_repeatLock)
        {
            StopRepeatTimerLocked();
            if (!repeatable || !IsUsageCurrentlyPressed(usage)) return;

            _repeatingUsage = usage;
            _repeatingAction = action;
            _repeatTicks = 0;
            _hidRepeatTimer = new Timer(_ => OnHidRepeatTick(), null, RepeatInitialDelayMs, RepeatIntervalMs);
        }
    }

    private void OnHidRepeatTick()
    {
        Action? actionToRun = null;
        lock (_repeatLock)
        {
            if (_repeatingUsage == 0 || _repeatingAction == null || SettingsModel.Shared.IsRecordingKey)
            {
                StopRepeatTimerLocked();
                return;
            }

            if (_repeatTicks >= MaxRepeatTicks)
            {
                StopRepeatTimerLocked();
                return;
            }

            _repeatTicks++;
            actionToRun = _repeatingAction;
        }

        if (actionToRun != null)
        {
            try
            {
                actionToRun();
            }
            catch (Exception ex)
            {
                ShanghaiLogger.Shared.Error($"HID 长按连发执行异常: {ex.Message}");
            }
        }
    }

    private void StopRepeatTimer()
    {
        lock (_repeatLock)
        {
            StopRepeatTimerLocked();
        }
    }

    private void StopRepeatTimerLocked()
    {
        _hidRepeatTimer?.Dispose();
        _hidRepeatTimer = null;
        _repeatingUsage = 0;
        _repeatingAction = null;
        _repeatTicks = 0;
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0)
        {
            return Win32Native.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        var info = Marshal.PtrToStructure<Win32Native.KBDLLHOOKSTRUCT>(lParam);
        // Do NOT filter out LLKHF_INJECTED: Windows hidserv, VHF, and wireless receivers
        // legitimately tag HID Consumer -> VK_* (e.g. VK_VOLUME_UP 0xAF) as LLKHF_INJECTED.
        if (info.dwExtraInfo == LuminaSelfInjectedTag)
        {
            return Win32Native.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        int msg = wParam.ToInt32();
        bool isKeyDown = msg == Win32Native.WM_KEYDOWN || msg == Win32Native.WM_SYSKEYDOWN;
        bool isKeyUp = msg == Win32Native.WM_KEYUP || msg == Win32Native.WM_SYSKEYUP;
        if (!isKeyDown && !isKeyUp)
        {
            return Win32Native.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        int vk = (int)info.vkCode;
        int scan = (int)info.scanCode;
        if (IsModifierKey(vk))
        {
            return Win32Native.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        bool ctrl = Win32Native.IsKeyPressed(Win32Native.VK_CONTROL)
            || Win32Native.IsKeyPressed(Win32Native.VK_LCONTROL)
            || Win32Native.IsKeyPressed(Win32Native.VK_RCONTROL);
        bool alt = Win32Native.IsKeyPressed(Win32Native.VK_MENU)
            || Win32Native.IsKeyPressed(Win32Native.VK_LMENU)
            || Win32Native.IsKeyPressed(Win32Native.VK_RMENU);
        bool shift = Win32Native.IsKeyPressed(Win32Native.VK_SHIFT)
            || Win32Native.IsKeyPressed(Win32Native.VK_LSHIFT)
            || Win32Native.IsKeyPressed(Win32Native.VK_RSHIFT);
        bool win = Win32Native.IsKeyPressed(Win32Native.VK_LWIN)
            || Win32Native.IsKeyPressed(Win32Native.VK_RWIN);

        var settings = SettingsModel.Shared;

        if (settings.IsRecordingKey)
        {
            if (isKeyDown)
            {
                MarkVkHandled(vk);
                KeyBinding captured = (!ctrl && !alt && !shift && !win && (vk == Win32Native.VK_ESCAPE || vk == Win32Native.VK_BACK))
                    ? KeyBinding.Unbound
                    : new KeyBinding
                    {
                        VirtualKey = vk,
                        ScanCode = scan,
                        HidConsumerUsage = 0,
                        Ctrl = ctrl,
                        Alt = alt,
                        Shift = shift,
                        Win = win
                    };

                ThreadPool.QueueUserWorkItem(_ => KeyCaptured?.Invoke(captured));
            }
            return (IntPtr)1;
        }

        if (settings.DebugMode && isKeyDown)
        {
            ShanghaiLogger.Shared.Debug($"键盘事件: vk=0x{vk:X2} scan={scan} flags=0x{info.flags:X2} ctrl={ctrl} alt={alt} shift={shift} win={win}");
        }

        if (settings.InterceptBrightness)
        {
            if (settings.KeyBrightnessDown.Matches(vk, scan, ctrl, alt, shift, win))
            {
                if (isKeyDown)
                {
                    MarkVkHandled(vk);
                    DispatchAction(BrightnessDownPressed);
                }
                return (IntPtr)1;
            }
            if (settings.KeyBrightnessUp.Matches(vk, scan, ctrl, alt, shift, win))
            {
                if (isKeyDown)
                {
                    MarkVkHandled(vk);
                    DispatchAction(BrightnessUpPressed);
                }
                return (IntPtr)1;
            }
        }

        if (settings.InterceptInputSwitch && settings.KeyInputSwitch.Matches(vk, scan, ctrl, alt, shift, win))
        {
            if (isKeyDown)
            {
                MarkVkHandled(vk);
                DispatchAction(InputSwitchPressed);
            }
            return (IntPtr)1;
        }

        if (settings.InterceptVolume)
        {
            if (settings.KeyVolumeUp.Matches(vk, scan, ctrl, alt, shift, win))
            {
                if (isKeyDown)
                {
                    MarkVkHandled(vk);
                    DispatchAction(VolumeUpPressed);
                }
                return (IntPtr)1;
            }
            if (settings.KeyVolumeDown.Matches(vk, scan, ctrl, alt, shift, win))
            {
                if (isKeyDown)
                {
                    MarkVkHandled(vk);
                    DispatchAction(VolumeDownPressed);
                }
                return (IntPtr)1;
            }
            if (settings.KeyVolumeMute.Matches(vk, scan, ctrl, alt, shift, win))
            {
                if (isKeyDown)
                {
                    MarkVkHandled(vk);
                    DispatchAction(VolumeMutePressed);
                }
                return (IntPtr)1;
            }
        }

        return Win32Native.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private static void DispatchAction(Action? action)
    {
        if (action == null) return;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                ShanghaiLogger.Shared.Error($"热键回调执行异常: {ex.Message}");
            }
        });
    }

    private static bool IsModifierKey(int vk) => vk is
        Win32Native.VK_SHIFT or Win32Native.VK_CONTROL or Win32Native.VK_MENU or
        Win32Native.VK_LSHIFT or Win32Native.VK_RSHIFT or
        Win32Native.VK_LCONTROL or Win32Native.VK_RCONTROL or
        Win32Native.VK_LMENU or Win32Native.VK_RMENU or
        Win32Native.VK_LWIN or Win32Native.VK_RWIN;

    public void Dispose() => Stop();
}
