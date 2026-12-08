using System;
using System.Management;
using Lumina.Core;

namespace Lumina.Services;

public static class WmiBrightnessService
{
    public static bool TryGetBrightness(out int brightness)
    {
        brightness = 50;
        try
        {
            using var searcher = new ManagementObjectSearcher("root\\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness");
            using var results = searcher.Get();
            foreach (ManagementObject obj in results)
            {
                using (obj)
                {
                    brightness = Convert.ToInt32(obj["CurrentBrightness"]);
                    brightness = StepMath.Clamp(brightness, 0, 100);
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            ShanghaiLogger.Shared.Debug($"WMI 亮度读取不可用: {ex.Message}");
        }
        return false;
    }

    public static bool SetBrightness(int brightness)
    {
        byte level = (byte)StepMath.Clamp(brightness, 0, 100);
        try
        {
            using var searcher = new ManagementObjectSearcher("root\\WMI", "SELECT * FROM WmiMonitorBrightnessMethods");
            using var results = searcher.Get();
            bool anyOk = false;
            foreach (ManagementObject obj in results)
            {
                using (obj)
                {
                    obj.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, level });
                    anyOk = true;
                }
            }
            return anyOk;
        }
        catch (Exception ex)
        {
            ShanghaiLogger.Shared.Debug($"WMI 亮度写入不可用: {ex.Message}");
            return false;
        }
    }
}
