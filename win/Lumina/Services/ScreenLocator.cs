using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Lumina.Interop;

namespace Lumina.Services;

public sealed record ScreenInfo
{
    public int Index { get; init; }
    public IntPtr HMonitor { get; init; }
    public string DeviceName { get; init; } = "";
    public string FriendlyName { get; init; } = "";
    public bool IsPrimary { get; init; }
    public bool IsBuiltin { get; init; }
    public int Left { get; init; }
    public int Top { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public int WorkLeft { get; init; }
    public int WorkTop { get; init; }
    public int WorkWidth { get; init; }
    public int WorkHeight { get; init; }
    public double DpiScale { get; init; } = 1.0;

    public string DisplayTitle => IsPrimary ? $"{FriendlyName} [主屏幕]" : FriendlyName;
    public string ResolutionText => $"{Width} × {Height}";
}

public static unsafe class ScreenLocator
{
    private sealed record DisplayConfigDetails(string FriendlyName, bool IsBuiltin);

    public static IReadOnlyList<ScreenInfo> GetAllScreens()
    {
        var configMap = QueryDisplayConfigDetails();
        var list = new List<ScreenInfo>();
        int idx = 1;

        Win32Native.MonitorEnumProc callback = (IntPtr hMon, IntPtr _, ref Win32Native.RECT _, IntPtr _) =>
        {
            var mi = new Win32Native.MONITORINFOEXW
            {
                cbSize = (uint)Marshal.SizeOf<Win32Native.MONITORINFOEXW>()
            };

            if (!Win32Native.GetMonitorInfoW(hMon, ref mi))
            {
                return true;
            }

            string deviceName = new string(mi.szDevice).TrimEnd('\0');
            bool isPrimary = (mi.dwFlags & Win32Native.MONITORINFOF_PRIMARY) != 0;

            uint dpiX = 96;
            try
            {
                _ = Win32Native.GetDpiForMonitor(hMon, 0, out dpiX, out _);
            }
            catch
            {
                dpiX = 96;
            }
            double dpiScale = dpiX > 0 ? dpiX / 96.0 : 1.0;

            configMap.TryGetValue(deviceName, out var details);
            bool isBuiltin = details?.IsBuiltin ?? false;
            string friendly = !string.IsNullOrWhiteSpace(details?.FriendlyName)
                ? details!.FriendlyName
                : (isBuiltin ? "内建显示屏" : $"外接显示器 {idx}");

            list.Add(new ScreenInfo
            {
                Index = idx,
                HMonitor = hMon,
                DeviceName = deviceName,
                FriendlyName = friendly,
                IsPrimary = isPrimary,
                IsBuiltin = isBuiltin,
                Left = mi.rcMonitor.Left,
                Top = mi.rcMonitor.Top,
                Width = mi.rcMonitor.Width,
                Height = mi.rcMonitor.Height,
                WorkLeft = mi.rcWork.Left,
                WorkTop = mi.rcWork.Top,
                WorkWidth = mi.rcWork.Width,
                WorkHeight = mi.rcWork.Height,
                DpiScale = dpiScale
            });

            idx++;
            return true;
        };

        Win32Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
        return list;
    }

    public static ScreenInfo? GetScreenByIndex(int displayId)
    {
        var screens = GetAllScreens();
        return screens.FirstOrDefault(s => s.Index == displayId)
            ?? screens.FirstOrDefault(s => s.IsPrimary)
            ?? screens.FirstOrDefault();
    }

    public static ScreenInfo CurrentScreenInfo()
    {
        var screens = GetAllScreens();
        if (screens.Count == 0)
        {
            return new ScreenInfo { Index = 1, FriendlyName = "默认显示器", IsPrimary = true };
        }

        if (Win32Native.GetCursorPos(out var pt))
        {
            IntPtr hMon = Win32Native.MonitorFromPoint(pt, Win32Native.MONITOR_DEFAULTTONEAREST);
            var matched = screens.FirstOrDefault(s => s.HMonitor == hMon);
            if (matched != null) return matched;
        }

        return screens.FirstOrDefault(s => s.IsPrimary) ?? screens[0];
    }

    public static int CurrentDisplayIndex() => CurrentScreenInfo().Index;

    public static bool IsBuiltinDisplay(int displayIndex)
    {
        var screen = GetScreenByIndex(displayIndex);
        return screen?.IsBuiltin ?? false;
    }

    public static IReadOnlyList<string> AllDisplaySummaries()
    {
        return GetAllScreens().Select(s =>
        {
            string mainTag = s.IsPrimary ? " [主屏幕]" : "";
            string typeTag = s.IsBuiltin ? " [内置显示屏]" : "";
            return $"显示器 {s.Index}{mainTag}{typeTag}: {s.FriendlyName} — {s.Width}×{s.Height} @ ({s.Left}, {s.Top})";
        }).ToList();
    }

    private static Dictionary<string, DisplayConfigDetails> QueryDisplayConfigDetails()
    {
        var result = new Dictionary<string, DisplayConfigDetails>(StringComparer.OrdinalIgnoreCase);

        try
        {
            int err = Win32Native.GetDisplayConfigBufferSizes(
                Win32Native.QDC_ONLY_ACTIVE_PATHS,
                out uint pathCount,
                out uint modeCount);
            if (err != 0 || pathCount == 0) return result;

            var paths = new Win32Native.DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = new Win32Native.DISPLAYCONFIG_MODE_INFO[modeCount];
            err = Win32Native.QueryDisplayConfig(
                Win32Native.QDC_ONLY_ACTIVE_PATHS,
                ref pathCount,
                paths,
                ref modeCount,
                modes,
                IntPtr.Zero);
            if (err != 0) return result;

            for (int i = 0; i < pathCount; i++)
            {
                var path = paths[i];

                var srcReq = new Win32Native.DISPLAYCONFIG_SOURCE_DEVICE_NAME
                {
                    header = new Win32Native.DISPLAYCONFIG_DEVICE_INFO_HEADER
                    {
                        type = Win32Native.DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME,
                        size = (uint)Marshal.SizeOf<Win32Native.DISPLAYCONFIG_SOURCE_DEVICE_NAME>(),
                        adapterId = path.sourceInfo.adapterId,
                        id = path.sourceInfo.id
                    }
                };
                if (Win32Native.DisplayConfigGetDeviceInfo(ref srcReq) != 0) continue;
                string gdiDevice = new string(srcReq.viewGdiDeviceName).TrimEnd('\0');
                if (string.IsNullOrWhiteSpace(gdiDevice)) continue;

                var tgtReq = new Win32Native.DISPLAYCONFIG_TARGET_DEVICE_NAME
                {
                    header = new Win32Native.DISPLAYCONFIG_DEVICE_INFO_HEADER
                    {
                        type = Win32Native.DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME,
                        size = (uint)Marshal.SizeOf<Win32Native.DISPLAYCONFIG_TARGET_DEVICE_NAME>(),
                        adapterId = path.targetInfo.adapterId,
                        id = path.targetInfo.id
                    }
                };
                string friendly = "";
                if (Win32Native.DisplayConfigGetDeviceInfo(ref tgtReq) == 0)
                {
                    friendly = new string(tgtReq.monitorFriendlyDeviceName).TrimEnd('\0').Trim();
                }

                uint tech = path.targetInfo.outputTechnology;
                bool isBuiltin = tech == Win32Native.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INTERNAL
                    || tech == Win32Native.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED
                    || tech == Win32Native.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_LVDS
                    || tech == Win32Native.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_UDI_EMBEDDED;

                result[gdiDevice] = new DisplayConfigDetails(friendly, isBuiltin);
            }
        }
        catch
        {
            // Fall back cleanly to EnumDisplayMonitors metadata only
        }

        return result;
    }
}
