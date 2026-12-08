using System;
using System.Globalization;

namespace Lumina.Core;

public static class StepMath
{
    public static int RoundToStep(int current, int step)
    {
        if (step <= 1) return current;
        int remainder = current % step;
        if (remainder < 0) remainder += step;
        if (remainder > (step / 2))
        {
            return current + (step - remainder);
        }
        return current - remainder;
    }

    public static int Clamp(int value, int min, int max)
    {
        if (min > max) (min, max) = (max, min);
        return Math.Max(min, Math.Min(max, value));
    }

    public static byte ParseVcpCode(string? param, byte fallback)
    {
        if (string.IsNullOrWhiteSpace(param)) return fallback;
        var trimmed = param.Trim().ToLowerInvariant();
        return trimmed switch
        {
            "luminance" => 0x10,
            "brightness" => 0x10,
            "contrast" => 0x12,
            "volume" => 0x62,
            "input" => 0x60,
            _ => TryParseNumericByte(trimmed, fallback)
        };
    }

    private static byte TryParseNumericByte(string text, byte fallback)
    {
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (byte.TryParse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte hexVal))
            {
                return hexVal;
            }
            return fallback;
        }

        if (byte.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte decVal))
        {
            return decVal;
        }

        return fallback;
    }
}
