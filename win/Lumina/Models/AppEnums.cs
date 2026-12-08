using System;
using System.Collections.Generic;
using System.Text;

namespace Lumina.Models;

public enum HudType
{
    Brightness,
    Volume,
    InputSource
}

public enum HudStyle
{
    Classic,
    Compact
}

public enum HudPosition
{
    TopCenter,
    Center,
    BottomCenter
}

public sealed record KeyBinding
{
    public const ushort HidUsageBrightnessUp = 0x006F;
    public const ushort HidUsageBrightnessDown = 0x0070;

    public int VirtualKey { get; init; } = -1;
    public int ScanCode { get; init; }
    public int HidConsumerUsage { get; init; }
    public bool Ctrl { get; init; }
    public bool Alt { get; init; }
    public bool Shift { get; init; }
    public bool Win { get; init; }

    public bool IsBound => VirtualKey > 0 || HidConsumerUsage > 0;

    public static KeyBinding Unbound => new() { VirtualKey = -1, HidConsumerUsage = 0 };

    public bool Matches(int vkCode, int scanCode, bool ctrl, bool alt, bool shift, bool win)
    {
        if (VirtualKey <= 0)
        {
            return !ctrl && !alt && !shift && !win
                && HidConsumerUsage > 0
                && vkCode > 0
                && TryMapConsumerUsageToVirtualKey((ushort)HidConsumerUsage) == vkCode;
        }
        if (VirtualKey != vkCode) return false;

        // Hardware media/launch/browser keys when bound without modifiers
        // can trigger regardless of held modifiers.
        bool isMediaKey = vkCode is >= 0xAA and <= 0xB7;
        if (isMediaKey && !Ctrl && !Alt && !Shift && !Win)
        {
            return true;
        }

        return Ctrl == ctrl && Alt == alt && Shift == shift && Win == win;
    }

    public bool MatchesHidConsumer(ushort consumerUsage)
    {
        if (consumerUsage == 0) return false;
        if (HidConsumerUsage > 0 && HidConsumerUsage == consumerUsage) return true;
        if (VirtualKey > 0 && !Ctrl && !Alt && !Shift && !Win)
        {
            return TryMapConsumerUsageToVirtualKey(consumerUsage) == VirtualKey;
        }
        return false;
    }

    public static int TryMapConsumerUsageToVirtualKey(ushort usage) => usage switch
    {
        0x00E2 => 0xAD, // VK_VOLUME_MUTE
        0x00EA => 0xAE, // VK_VOLUME_DOWN
        0x00E9 => 0xAF, // VK_VOLUME_UP
        0x00B5 => 0xB0, // VK_MEDIA_NEXT_TRACK
        0x00B6 => 0xB1, // VK_MEDIA_PREV_TRACK
        0x00B7 => 0xB2, // VK_MEDIA_STOP
        0x00CD => 0xB3, // VK_MEDIA_PLAY_PAUSE
        0x018A => 0xB4, // VK_LAUNCH_MAIL
        0x0183 => 0xB5, // VK_LAUNCH_MEDIA_SELECT
        0x0192 => 0xB6, // VK_LAUNCH_APP1 (Calculator)
        0x0194 => 0xB7, // VK_LAUNCH_APP2 (Explorer)
        0x0221 => 0xAA, // VK_BROWSER_SEARCH
        0x0223 => 0xAC, // VK_BROWSER_HOME
        _ => -1
    };

    public static bool IsConsumerUsageTranslatedToVk(ushort usage)
        => TryMapConsumerUsageToVirtualKey(usage) > 0;

    public string ToDisplayString()
    {
        if (!IsBound) return "未绑定";
        if (HidConsumerUsage > 0 && VirtualKey <= 0)
        {
            return FormatHidConsumerUsageName(HidConsumerUsage);
        }

        var parts = new List<string>(5);
        if (Ctrl) parts.Add("Ctrl");
        if (Alt) parts.Add("Alt");
        if (Shift) parts.Add("Shift");
        if (Win) parts.Add("Win");
        parts.Add(FormatVirtualKeyName(VirtualKey));
        return string.Join(" + ", parts);
    }

    public static string FormatHidConsumerUsageName(int usage)
    {
        return usage switch
        {
            0x006F => "亮度增加键 (HID 0x6F)",
            0x0070 => "亮度降低键 (HID 0x70)",
            0x0072 => "背光切换键 (HID 0x72)",
            0x00E9 => "Vol Up (HID 0xE9)",
            0x00EA => "Vol Down (HID 0xEA)",
            0x00E2 => "Mute (HID 0xE2)",
            0x00CD => "Play/Pause (HID 0xCD)",
            0x029F => "Mission Control (HID 0x29F)",
            0x02A0 or 0x02A1 or 0x02A2 => $"Launchpad (HID 0x{usage:X})",
            _ => $"媒体键 (HID 0x{usage:X2})"
        };
    }

    public static string FormatVirtualKeyName(int vk)
    {
        return vk switch
        {
            0xAD => "Mute (0xAD)",
            0xAE => "Vol Down (0xAE)",
            0xAF => "Vol Up (0xAF)",
            0xB0 => "Next Track",
            0xB1 => "Prev Track",
            0xB2 => "Stop",
            0xB3 => "Play/Pause",
            >= 0x70 and <= 0x87 => $"F{vk - 0x6F}",
            >= 0x30 and <= 0x39 => ((char)vk).ToString(),
            >= 0x41 and <= 0x5A => ((char)vk).ToString(),
            0x20 => "Space",
            0x25 => "Left",
            0x26 => "Up",
            0x27 => "Right",
            0x28 => "Down",
            0x21 => "PageUp",
            0x22 => "PageDown",
            0x23 => "End",
            0x24 => "Home",
            0x2D => "Insert",
            0x2E => "Delete",
            0xBB => "=",
            0xBD => "-",
            0xDB => "[",
            0xDD => "]",
            _ => $"0x{vk:X2}"
        };
    }
}

public sealed record PresetItem<T>(T Value, string DisplayName);

public sealed record InputSourcePreset(int Code, string ShortName, string ComboLabel);

public static class InputSourcePresets
{
    public static readonly IReadOnlyList<InputSourcePreset> All = new[]
    {
        new InputSourcePreset(25, "Thunderbolt / USB-C", "Thunderbolt / USB-C · Dell (25)"),
        new InputSourcePreset(27, "USB-C", "USB-C · DP Alt (27)"),
        new InputSourcePreset(26, "USB-C / TB (0x1A)", "USB-C / TB 备选 (26)"),
        new InputSourcePreset(31, "Thunderbolt (0x1F)", "Thunderbolt 备选 (31)"),
        new InputSourcePreset(15, "DisplayPort", "DisplayPort (15)"),
        new InputSourcePreset(16, "DisplayPort-2", "DisplayPort-2 (16)"),
        new InputSourcePreset(17, "HDMI-1", "HDMI-1 (17)"),
        new InputSourcePreset(18, "HDMI-2", "HDMI-2 (18)")
    };

    public static int ExtractActiveInputCode(int rawVcpReply) => rawVcpReply & 0xFF;

    public static bool IsPresetCode(int code)
    {
        foreach (var preset in All)
        {
            if (preset.Code == code) return true;
        }
        return false;
    }

    public static string GetShortName(int code)
    {
        foreach (var preset in All)
        {
            if (preset.Code == code) return preset.ShortName;
        }
        return $"VCP {code}";
    }

    public static string DescribeCode(int code)
    {
        foreach (var preset in All)
        {
            if (preset.Code == code) return $"{code} (0x{code:X2} · {preset.ShortName})";
        }
        return $"{code} (0x{code:X2})";
    }

    public static int ChooseNextInputIndex(int? hardwareActiveVcp, int lastMemoryIndex, int sourceA, int sourceB)
    {
        if (hardwareActiveVcp.HasValue && sourceA != sourceB)
        {
            if (hardwareActiveVcp.Value == sourceA) return 1;
            if (hardwareActiveVcp.Value == sourceB) return 0;
        }
        int safeIdx = lastMemoryIndex is 0 or 1 ? lastMemoryIndex : 0;
        return (safeIdx + 1) % 2;
    }
}
