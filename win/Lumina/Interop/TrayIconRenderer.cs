using System;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Lumina.Interop;

internal static unsafe class TrayIconRenderer
{
    public static bool IsSystemLightTaskbar()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("SystemUsesLightTheme") is int val)
            {
                return val == 1;
            }
        }
        catch
        {
            // Default to dark taskbar if registry read fails
        }
        return false;
    }

    public static IntPtr CreateFluentDisplayTrayIcon(bool lightTaskbar)
    {
        int size = Math.Clamp(Win32Native.GetSystemMetrics(Win32Native.SM_CXSMICON), 16, 64);

        var bmi = new Win32Native.BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<Win32Native.BITMAPINFOHEADER>(),
            biWidth = size,
            biHeight = -size, // top-down DIB
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0 // BI_RGB
        };

        IntPtr hColorBmp = Win32Native.CreateDIBSection(IntPtr.Zero, ref bmi, 0, out IntPtr bitsPtr, IntPtr.Zero, 0);
        if (hColorBmp == IntPtr.Zero || bitsPtr == IntPtr.Zero)
        {
            if (hColorBmp != IntPtr.Zero) Win32Native.DeleteObject(hColorBmp);
            return IntPtr.Zero;
        }

        IntPtr hMaskBmp = Win32Native.CreateBitmap(size, size, 1, 1, IntPtr.Zero);
        if (hMaskBmp == IntPtr.Zero)
        {
            Win32Native.DeleteObject(hColorBmp);
            return IntPtr.Zero;
        }

        try
        {
            byte* pixels = (byte*)bitsPtr;
            byte r = lightTaskbar ? (byte)24 : (byte)246;
            byte g = lightTaskbar ? (byte)24 : (byte)246;
            byte b = lightTaskbar ? (byte)26 : (byte)248;

            for (int py = 0; py < size; py++)
            {
                float y = (py + 0.5f) / size;
                for (int px = 0; px < size; px++)
                {
                    float x = (px + 0.5f) / size;
                    float sdf = EvaluateMonitorSunSdf(x, y);
                    float cov = Math.Clamp(0.5f - sdf * size, 0f, 1f);
                    byte a = (byte)MathF.Round(cov * 242f);

                    int idx = (py * size + px) * 4;
                    // Windows alpha-blended HICON uses straight BGRA when alpha > 0, or premultiplied zero when 0
                    if (a == 0)
                    {
                        pixels[idx + 0] = 0;
                        pixels[idx + 1] = 0;
                        pixels[idx + 2] = 0;
                        pixels[idx + 3] = 0;
                    }
                    else
                    {
                        float alphaNorm = a / 255f;
                        pixels[idx + 0] = (byte)MathF.Round(b * alphaNorm);
                        pixels[idx + 1] = (byte)MathF.Round(g * alphaNorm);
                        pixels[idx + 2] = (byte)MathF.Round(r * alphaNorm);
                        pixels[idx + 3] = a;
                    }
                }
            }

            var iconInfo = new Win32Native.ICONINFO
            {
                fIcon = true,
                hbmMask = hMaskBmp,
                hbmColor = hColorBmp
            };

            return Win32Native.CreateIconIndirect(ref iconInfo);
        }
        finally
        {
            Win32Native.DeleteObject(hMaskBmp);
            Win32Native.DeleteObject(hColorBmp);
        }
    }

    private static float EvaluateMonitorSunSdf(float x, float y)
    {
        // 1. Monitor rounded bezel: center (0.50, 0.41), half-size (0.38, 0.25), radius 0.09, stroke 0.038
        float frameBox = SdRoundedBox(x - 0.50f, y - 0.41f, 0.38f, 0.25f, 0.09f);
        float dFrame = MathF.Abs(frameBox) - 0.038f;

        // 2. Stand vertical neck: (0.50, 0.66) to (0.50, 0.83)
        float dNeck = SdCapsule(x, y, 0.50f, 0.66f, 0.50f, 0.83f) - 0.038f;

        // 3. Stand horizontal base: (0.31, 0.84) to (0.69, 0.84)
        float dBase = SdCapsule(x, y, 0.31f, 0.84f, 0.69f, 0.84f) - 0.038f;

        // 4. Inner brightness sun: center (0.50, 0.41)
        float dSunCore = MathF.Sqrt((x - 0.50f) * (x - 0.50f) + (y - 0.41f) * (y - 0.41f)) - 0.068f;
        float dMin = MathF.Min(MathF.Min(dFrame, dNeck), MathF.Min(dBase, dSunCore));

        // 8 radial rays from r=0.115 to r=0.148
        for (int i = 0; i < 8; i++)
        {
            float angle = i * (MathF.PI / 4f);
            float cos = MathF.Cos(angle);
            float sin = MathF.Sin(angle);
            float x1 = 0.50f + cos * 0.115f;
            float y1 = 0.41f + sin * 0.115f;
            float x2 = 0.50f + cos * 0.148f;
            float y2 = 0.41f + sin * 0.148f;
            float dRay = SdCapsule(x, y, x1, y1, x2, y2) - 0.022f;
            if (dRay < dMin) dMin = dRay;
        }

        return dMin;
    }

    private static float SdRoundedBox(float px, float py, float bx, float by, float r)
    {
        float qx = MathF.Abs(px) - bx + r;
        float qy = MathF.Abs(py) - by + r;
        float outDist = MathF.Sqrt(MathF.Max(qx, 0f) * MathF.Max(qx, 0f) + MathF.Max(qy, 0f) * MathF.Max(qy, 0f));
        float inDist = MathF.Min(MathF.Max(qx, qy), 0f);
        return outDist + inDist - r;
    }

    private static float SdCapsule(float px, float py, float ax, float ay, float bx, float by)
    {
        float pax = px - ax;
        float pay = py - ay;
        float bax = bx - ax;
        float bay = by - ay;
        float denom = bax * bax + bay * bay;
        float h = denom > 1e-6f ? Math.Clamp((pax * bax + pay * bay) / denom, 0f, 1f) : 0f;
        float dx = pax - bax * h;
        float dy = pay - bay * h;
        return MathF.Sqrt(dx * dx + dy * dy);
    }
}
