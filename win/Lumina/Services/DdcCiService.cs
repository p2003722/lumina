using System;
using System.Runtime.InteropServices;
using Lumina.Core;
using Lumina.Interop;

namespace Lumina.Services;

public static class DdcCiService
{
    private static readonly object IoLock = new();

    public static bool TryGetVcpFeature(IntPtr hMonitor, byte vcpCode, out int current, out int max)
    {
        current = 0;
        max = 100;
        if (hMonitor == IntPtr.Zero) return false;

        lock (IoLock)
        {
            if (!Win32Native.GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) || count == 0)
            {
                return false;
            }

            var monitors = new Win32Native.PHYSICAL_MONITOR[count];
            if (!Win32Native.GetPhysicalMonitorsFromHMONITOR(hMonitor, count, monitors))
            {
                return false;
            }

            try
            {
                foreach (var pm in monitors)
                {
                    if (Win32Native.GetVCPFeatureAndVCPFeatureReply(pm.hPhysicalMonitor, vcpCode, out _, out uint curVal, out uint maxVal))
                    {
                        current = (int)curVal;
                        max = (int)maxVal;
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                ShanghaiLogger.Shared.Debug($"DDC/CI 读取异常 (VCP 0x{vcpCode:X2}): {ex.Message}");
            }
            finally
            {
                Win32Native.DestroyPhysicalMonitors(count, monitors);
            }
        }

        return false;
    }

    public static bool TryGetNormalizedPercentage(IntPtr hMonitor, byte vcpCode, out int percent)
    {
        percent = 50;
        if (!TryGetVcpFeature(hMonitor, vcpCode, out int current, out int max))
        {
            return false;
        }

        if (max > 0 && max != 100)
        {
            percent = StepMath.Clamp((int)Math.Round(current * 100.0 / max), 0, 100);
        }
        else
        {
            percent = StepMath.Clamp(current, 0, 100);
        }

        return true;
    }

    public static bool TryGetInputSource(IntPtr hMonitor, byte vcpCode, out int activeInputCode, out int rawCurrent)
    {
        activeInputCode = 0;
        rawCurrent = 0;
        if (!TryGetVcpFeature(hMonitor, vcpCode, out rawCurrent, out _))
        {
            return false;
        }
        activeInputCode = Lumina.Models.InputSourcePresets.ExtractActiveInputCode(rawCurrent);
        return activeInputCode > 0;
    }

    public static bool SetVcpFeature(IntPtr hMonitor, byte vcpCode, uint rawValue)
    {
        if (hMonitor == IntPtr.Zero) return false;

        lock (IoLock)
        {
            if (!Win32Native.GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) || count == 0)
            {
                return false;
            }

            var monitors = new Win32Native.PHYSICAL_MONITOR[count];
            if (!Win32Native.GetPhysicalMonitorsFromHMONITOR(hMonitor, count, monitors))
            {
                return false;
            }

            bool anyOk = false;
            try
            {
                foreach (var pm in monitors)
                {
                    if (Win32Native.SetVCPFeature(pm.hPhysicalMonitor, vcpCode, rawValue))
                    {
                        anyOk = true;
                    }
                    else
                    {
                        int err = Marshal.GetLastWin32Error();
                        ShanghaiLogger.Shared.Debug($"SetVCPFeature 失败 (VCP 0x{vcpCode:X2}, val={rawValue}, err={err})");
                    }
                }
            }
            catch (Exception ex)
            {
                ShanghaiLogger.Shared.Error($"DDC/CI 写入异常 (VCP 0x{vcpCode:X2}): {ex.Message}");
            }
            finally
            {
                Win32Native.DestroyPhysicalMonitors(count, monitors);
            }

            return anyOk;
        }
    }

    public static bool SetNormalizedPercentage(IntPtr hMonitor, byte vcpCode, int percent)
    {
        int clamped = StepMath.Clamp(percent, 0, 100);
        uint targetRaw = (uint)clamped;

        if (TryGetVcpFeature(hMonitor, vcpCode, out _, out int max) && max > 0 && max != 100)
        {
            targetRaw = (uint)Math.Clamp((int)Math.Round(clamped * max / 100.0), 0, max);
        }

        return SetVcpFeature(hMonitor, vcpCode, targetRaw);
    }
}
