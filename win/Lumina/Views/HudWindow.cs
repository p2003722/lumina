using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Lumina.Core;
using Lumina.Interop;
using Lumina.Models;
using Lumina.Services;
using Microsoft.UI.Dispatching;

namespace Lumina.Views;

public sealed unsafe class HudWindow : IDisposable
{
    private const string WindowClassName = "LuminaLiquidGlassHudWnd";
    private const float PadDip = 22f;
    private const double FadeInMs = 140.0;
    private const double FadeOutMs = 320.0;

    private readonly Win32Native.WndProcDelegate _wndProc;
    private readonly DispatcherQueueTimer? _animTimer;
    private IntPtr _hwnd;
    private bool _classRegistered;
    private bool _disposed;

    // Animation & display state
    private enum AnimPhase { Hidden, FadingIn, Visible, FadingOut }
    private AnimPhase _phase = AnimPhase.Hidden;
    private long _phaseStartTick;
    private long _lastBackdropCaptureTick;
    private double _holdDurationMs = 1200.0;

    private float _displayedValue = 50f;
    private float _targetValue = 50f;
    private string _titleText = "";
    private string _inputTargetLabel = "";
    private string _inputBadgeLabel = "";
    private HudType _hudType = HudType.Brightness;
    private HudStyle _hudStyle = HudStyle.Compact;
    private HudPosition _hudPosition = HudPosition.BottomCenter;
    private int _screenIndex = 1;

    // Cached window & blurred backdrop
    private int _winX;
    private int _winY;
    private int _winW;
    private int _winH;
    private float _scale = 1f;
    private byte[]? _blurredBg;
    private int _bgHalfW;
    private int _bgHalfH;
    private bool _hasCapturedBackdrop;

    public HudWindow()
    {
        _wndProc = Win32Native.DefWindowProcW;
        CreateLayeredWindow();

        var queue = DispatcherQueue.GetForCurrentThread();
        if (queue != null)
        {
            _animTimer = queue.CreateTimer();
            _animTimer.Interval = TimeSpan.FromMilliseconds(16);
            _animTimer.Tick += (_, _) => OnAnimationTick();
        }
    }

    public void ShowHud(int value, int screenIndex, HudType type)
    {
        if (_disposed || _hwnd == IntPtr.Zero) return;

        var settings = SettingsModel.Shared;
        int clamped = StepMath.Clamp(value, 0, 100);
        bool wasHidden = _phase == AnimPhase.Hidden;

        _targetValue = clamped;
        if (wasHidden)
        {
            _displayedValue = clamped;
        }

        _screenIndex = screenIndex;
        _hudType = type;
        _hudStyle = settings.HudStyle;
        _hudPosition = settings.HudPosition;
        _holdDurationMs = Math.Max(400.0, settings.HudDuration * 1000.0);
        _titleText = ResolveTitle(screenIndex, type, settings);

        UpdateWindowGeometry();

        long now = Stopwatch.GetTimestamp();
        if (wasHidden || _phase == AnimPhase.FadingOut)
        {
            _phase = AnimPhase.FadingIn;
            _phaseStartTick = now;
            CaptureAndBlurBackdrop();
            RenderAndBlitFrame(masterAlpha: wasHidden ? (byte)32 : (byte)220);
            Win32Native.ShowWindow(_hwnd, Win32Native.SW_SHOWNOACTIVATE);
            Win32Native.SetWindowPos(
                _hwnd,
                Win32Native.HWND_TOPMOST,
                _winX, _winY, _winW, _winH,
                Win32Native.SWP_NOACTIVATE | Win32Native.SWP_SHOWWINDOW);
        }
        else
        {
            _phase = AnimPhase.Visible;
            _phaseStartTick = now;
        }

        if (_animTimer != null && !_animTimer.IsRunning)
        {
            _animTimer.Start();
        }
    }

    public void ShowInputSwitchHud(string targetName, int targetVcp, int screenIndex)
    {
        if (_disposed || _hwnd == IntPtr.Zero) return;

        var settings = SettingsModel.Shared;
        bool wasHidden = _phase == AnimPhase.Hidden;

        _screenIndex = screenIndex;
        _hudType = HudType.InputSource;
        _hudStyle = settings.HudStyle;
        _hudPosition = settings.HudPosition;
        _holdDurationMs = Math.Max(600.0, settings.HudDuration * 1000.0);
        _titleText = ResolveTitle(screenIndex, HudType.InputSource, settings);
        _inputTargetLabel = string.IsNullOrWhiteSpace(targetName) ? $"VCP {targetVcp}" : targetName;
        _inputBadgeLabel = $"0x{targetVcp:X2} · {targetVcp}";

        UpdateWindowGeometry();

        long now = Stopwatch.GetTimestamp();
        if (wasHidden || _phase == AnimPhase.FadingOut)
        {
            _phase = AnimPhase.FadingIn;
            _phaseStartTick = now;
            CaptureAndBlurBackdrop();
            RenderAndBlitFrame(masterAlpha: wasHidden ? (byte)32 : (byte)220);
            Win32Native.ShowWindow(_hwnd, Win32Native.SW_SHOWNOACTIVATE);
            Win32Native.SetWindowPos(
                _hwnd,
                Win32Native.HWND_TOPMOST,
                _winX, _winY, _winW, _winH,
                Win32Native.SWP_NOACTIVATE | Win32Native.SWP_SHOWWINDOW);
        }
        else
        {
            _phase = AnimPhase.Visible;
            _phaseStartTick = now;
            CaptureAndBlurBackdrop();
            RenderAndBlitFrame(masterAlpha: 255);
        }

        if (_animTimer != null && !_animTimer.IsRunning)
        {
            _animTimer.Start();
        }
    }

    public void RenderTestFrame()
    {
        if (_disposed || _hwnd == IntPtr.Zero) return;

        _hudStyle = HudStyle.Compact;
        _hudType = HudType.Brightness;
        _titleText = "Lumina Self-Test";
        _displayedValue = 75f;
        _targetValue = 75f;
        UpdateWindowGeometry();
        CaptureAndBlurBackdrop();
        RenderAndBlitFrame(255);

        _hudType = HudType.InputSource;
        _titleText = "Lumina Input Test · 同步";
        _inputTargetLabel = "Thunderbolt / USB-C";
        _inputBadgeLabel = "0x19 · 25";
        UpdateWindowGeometry();
        RenderAndBlitFrame(255);

        _hudStyle = HudStyle.Classic;
        UpdateWindowGeometry();
        RenderAndBlitFrame(255);

        Win32Native.ShowWindow(_hwnd, Win32Native.SW_HIDE);
    }

    public void Close() => Dispose();

    private void CreateLayeredWindow()
    {
        IntPtr hInstance = Win32Native.GetModuleHandleW(null);
        fixed (char* classNamePtr = WindowClassName)
        {
            var wc = new Win32Native.WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<Win32Native.WNDCLASSEXW>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                hInstance = hInstance,
                lpszClassName = classNamePtr
            };
            _classRegistered = Win32Native.RegisterClassExW(ref wc) != 0;
        }

        uint exStyle = Win32Native.WS_EX_LAYERED
            | Win32Native.WS_EX_TRANSPARENT
            | Win32Native.WS_EX_TOPMOST
            | Win32Native.WS_EX_TOOLWINDOW
            | Win32Native.WS_EX_NOACTIVATE;

        _hwnd = Win32Native.CreateWindowExW(
            exStyle,
            WindowClassName,
            "LuminaHudOverlay",
            Win32Native.WS_POPUP,
            0, 0, 1, 1,
            IntPtr.Zero,
            IntPtr.Zero,
            hInstance,
            IntPtr.Zero);

        if (_hwnd != IntPtr.Zero)
        {
            int cornerPref = Win32Native.DWMWCP_DONOTROUND;
            Win32Native.DwmSetWindowAttribute(_hwnd, Win32Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));
            Win32Native.SetWindowDisplayAffinity(_hwnd, Win32Native.WDA_EXCLUDEFROMCAPTURE);
        }
    }

    private void UpdateWindowGeometry()
    {
        var screen = ScreenLocator.GetScreenByIndex(_screenIndex) ?? ScreenLocator.CurrentScreenInfo();
        _scale = (float)(screen.DpiScale > 0 ? screen.DpiScale : 1.0);

        float bodyW = _hudStyle == HudStyle.Compact ? 360f : 196f;
        float bodyH = _hudStyle == HudStyle.Compact ? 70f : 196f;

        int padPx = (int)MathF.Round(PadDip * _scale);
        int bodyWPx = (int)MathF.Round(bodyW * _scale);
        int bodyHPx = (int)MathF.Round(bodyH * _scale);

        _winW = bodyWPx + padPx * 2;
        _winH = bodyHPx + padPx * 2;

        int bodyX = screen.WorkLeft + (screen.WorkWidth - bodyWPx) / 2;
        int topMargin = (int)MathF.Round(48f * _scale);
        int bottomMargin = (int)MathF.Round(68f * _scale);

        int bodyY = _hudPosition switch
        {
            HudPosition.TopCenter => screen.WorkTop + topMargin,
            HudPosition.Center => screen.WorkTop + (screen.WorkHeight - bodyHPx) / 2,
            _ => screen.WorkTop + screen.WorkHeight - bodyHPx - bottomMargin
        };

        _winX = bodyX - padPx;
        _winY = bodyY - padPx;
    }

    private void OnAnimationTick()
    {
        if (_disposed || _hwnd == IntPtr.Zero || _phase == AnimPhase.Hidden)
        {
            _animTimer?.Stop();
            return;
        }

        double elapsedMs = Stopwatch.GetElapsedTime(_phaseStartTick).TotalMilliseconds;
        double sinceCaptureMs = Stopwatch.GetElapsedTime(_lastBackdropCaptureTick).TotalMilliseconds;
        if (sinceCaptureMs >= 130.0)
        {
            CaptureAndBlurBackdrop();
        }

        // Smooth value interpolation toward target
        float diff = _targetValue - _displayedValue;
        _displayedValue = MathF.Abs(diff) < 0.2f ? _targetValue : _displayedValue + diff * 0.36f;

        byte masterAlpha = 255;
        switch (_phase)
        {
            case AnimPhase.FadingIn:
                if (elapsedMs >= FadeInMs)
                {
                    _phase = AnimPhase.Visible;
                    _phaseStartTick = Stopwatch.GetTimestamp();
                    masterAlpha = 255;
                }
                else
                {
                    double t = elapsedMs / FadeInMs;
                    double eased = 1.0 - Math.Pow(1.0 - t, 2.2);
                    masterAlpha = (byte)Math.Clamp((int)Math.Round(eased * 255.0), 1, 255);
                }
                break;

            case AnimPhase.Visible:
                if (elapsedMs >= _holdDurationMs)
                {
                    _phase = AnimPhase.FadingOut;
                    _phaseStartTick = Stopwatch.GetTimestamp();
                }
                break;

            case AnimPhase.FadingOut:
                if (elapsedMs >= FadeOutMs)
                {
                    _phase = AnimPhase.Hidden;
                    _animTimer?.Stop();
                    Win32Native.ShowWindow(_hwnd, Win32Native.SW_HIDE);
                    return;
                }
                else
                {
                    double t = elapsedMs / FadeOutMs;
                    double eased = Math.Pow(1.0 - t, 1.8);
                    masterAlpha = (byte)Math.Clamp((int)Math.Round(eased * 255.0), 0, 255);
                }
                break;
        }

        RenderAndBlitFrame(masterAlpha);
    }

    private void CaptureAndBlurBackdrop()
    {
        _lastBackdropCaptureTick = Stopwatch.GetTimestamp();
        _hasCapturedBackdrop = false;

        if (_winW <= 0 || _winH <= 0) return;

        IntPtr screenDc = Win32Native.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return;

        IntPtr memDc = Win32Native.CreateCompatibleDC(screenDc);
        if (memDc == IntPtr.Zero)
        {
            Win32Native.ReleaseDC(IntPtr.Zero, screenDc);
            return;
        }

        var bmi = new Win32Native.BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<Win32Native.BITMAPINFOHEADER>(),
            biWidth = _winW,
            biHeight = -_winH,
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0
        };

        IntPtr dib = Win32Native.CreateDIBSection(screenDc, ref bmi, 0, out IntPtr bitsPtr, IntPtr.Zero, 0);
        if (dib == IntPtr.Zero || bitsPtr == IntPtr.Zero)
        {
            if (dib != IntPtr.Zero) Win32Native.DeleteObject(dib);
            Win32Native.DeleteDC(memDc);
            Win32Native.ReleaseDC(IntPtr.Zero, screenDc);
            return;
        }

        IntPtr oldObj = Win32Native.SelectObject(memDc, dib);
        try
        {
            bool copied = Win32Native.BitBlt(memDc, 0, 0, _winW, _winH, screenDc, _winX, _winY, Win32Native.SRCCOPY);
            if (!copied) return;

            byte* src = (byte*)bitsPtr;
            int hw = Math.Max(1, _winW / 2);
            int hh = Math.Max(1, _winH / 2);
            _bgHalfW = hw;
            _bgHalfH = hh;

            int len = hw * hh * 3;
            if (_blurredBg == null || _blurredBg.Length < len)
            {
                _blurredBg = new byte[len];
            }

            // Downsample 2x2
            long nonZeroSum = 0;
            for (int y = 0; y < hh; y++)
            {
                int sy0 = y * 2;
                int sy1 = Math.Min(_winH - 1, sy0 + 1);
                for (int x = 0; x < hw; x++)
                {
                    int sx0 = x * 2;
                    int sx1 = Math.Min(_winW - 1, sx0 + 1);
                    int i00 = (sy0 * _winW + sx0) * 4;
                    int i01 = (sy0 * _winW + sx1) * 4;
                    int i10 = (sy1 * _winW + sx0) * 4;
                    int i11 = (sy1 * _winW + sx1) * 4;

                    byte b = (byte)((src[i00 + 0] + src[i01 + 0] + src[i10 + 0] + src[i11 + 0]) >> 2);
                    byte g = (byte)((src[i00 + 1] + src[i01 + 1] + src[i10 + 1] + src[i11 + 1]) >> 2);
                    byte r = (byte)((src[i00 + 2] + src[i01 + 2] + src[i10 + 2] + src[i11 + 2]) >> 2);

                    int dIdx = (y * hw + x) * 3;
                    _blurredBg[dIdx + 0] = b;
                    _blurredBg[dIdx + 1] = g;
                    _blurredBg[dIdx + 2] = r;
                    nonZeroSum += b + g + r;
                }
            }

            if (nonZeroSum == 0)
            {
                // Headless/sandbox desktop capture yields all black; fall back to clean dark smoked glass
                return;
            }

            int radius = Math.Clamp((int)MathF.Round(10f * _scale), 5, 22);
            var temp = new byte[len];
            for (int pass = 0; pass < 3; pass++)
            {
                BoxBlurHorizontal(_blurredBg, temp, hw, hh, radius);
                BoxBlurVertical(temp, _blurredBg, hw, hh, radius);
            }
            _hasCapturedBackdrop = true;
        }
        finally
        {
            Win32Native.SelectObject(memDc, oldObj);
            Win32Native.DeleteObject(dib);
            Win32Native.DeleteDC(memDc);
            Win32Native.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private static void BoxBlurHorizontal(byte[] src, byte[] dst, int w, int h, int radius)
    {
        int diam = radius * 2 + 1;
        for (int y = 0; y < h; y++)
        {
            int row = y * w * 3;
            int sumB = 0, sumG = 0, sumR = 0;
            for (int kx = -radius; kx <= radius; kx++)
            {
                int cx = Math.Clamp(kx, 0, w - 1);
                int idx = row + cx * 3;
                sumB += src[idx + 0];
                sumG += src[idx + 1];
                sumR += src[idx + 2];
            }

            for (int x = 0; x < w; x++)
            {
                int outIdx = row + x * 3;
                dst[outIdx + 0] = (byte)(sumB / diam);
                dst[outIdx + 1] = (byte)(sumG / diam);
                dst[outIdx + 2] = (byte)(sumR / diam);

                int remX = Math.Clamp(x - radius, 0, w - 1);
                int addX = Math.Clamp(x + radius + 1, 0, w - 1);
                int remIdx = row + remX * 3;
                int addIdx = row + addX * 3;

                sumB += src[addIdx + 0] - src[remIdx + 0];
                sumG += src[addIdx + 1] - src[remIdx + 1];
                sumR += src[addIdx + 2] - src[remIdx + 2];
            }
        }
    }

    private static void BoxBlurVertical(byte[] src, byte[] dst, int w, int h, int radius)
    {
        int diam = radius * 2 + 1;
        int stride = w * 3;
        for (int x = 0; x < w; x++)
        {
            int col = x * 3;
            int sumB = 0, sumG = 0, sumR = 0;
            for (int ky = -radius; ky <= radius; ky++)
            {
                int cy = Math.Clamp(ky, 0, h - 1);
                int idx = cy * stride + col;
                sumB += src[idx + 0];
                sumG += src[idx + 1];
                sumR += src[idx + 2];
            }

            for (int y = 0; y < h; y++)
            {
                int outIdx = y * stride + col;
                dst[outIdx + 0] = (byte)(sumB / diam);
                dst[outIdx + 1] = (byte)(sumG / diam);
                dst[outIdx + 2] = (byte)(sumR / diam);

                int remY = Math.Clamp(y - radius, 0, h - 1);
                int addY = Math.Clamp(y + radius + 1, 0, h - 1);
                int remIdx = remY * stride + col;
                int addIdx = addY * stride + col;

                sumB += src[addIdx + 0] - src[remIdx + 0];
                sumG += src[addIdx + 1] - src[remIdx + 1];
                sumR += src[addIdx + 2] - src[remIdx + 2];
            }
        }
    }

    private void RenderAndBlitFrame(byte masterAlpha)
    {
        if (_winW <= 0 || _winH <= 0) return;

        IntPtr screenDc = Win32Native.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return;

        IntPtr memDc = Win32Native.CreateCompatibleDC(screenDc);
        if (memDc == IntPtr.Zero)
        {
            Win32Native.ReleaseDC(IntPtr.Zero, screenDc);
            return;
        }

        var bmi = new Win32Native.BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<Win32Native.BITMAPINFOHEADER>(),
            biWidth = _winW,
            biHeight = -_winH,
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0
        };

        IntPtr dib = Win32Native.CreateDIBSection(screenDc, ref bmi, 0, out IntPtr bitsPtr, IntPtr.Zero, 0);
        if (dib == IntPtr.Zero || bitsPtr == IntPtr.Zero)
        {
            if (dib != IntPtr.Zero) Win32Native.DeleteObject(dib);
            Win32Native.DeleteDC(memDc);
            Win32Native.ReleaseDC(IntPtr.Zero, screenDc);
            return;
        }

        IntPtr oldObj = Win32Native.SelectObject(memDc, dib);
        try
        {
            byte* px = (byte*)bitsPtr;
            if (_hudStyle == HudStyle.Compact)
            {
                DrawCompactLiquidGlass(px);
            }
            else
            {
                DrawClassicLiquidGlass(px);
            }

            var dstPt = new Win32Native.POINT { X = _winX, Y = _winY };
            var size = new Win32Native.SIZE { cx = _winW, cy = _winH };
            var srcPt = new Win32Native.POINT { X = 0, Y = 0 };
            var blend = new Win32Native.BLENDFUNCTION
            {
                BlendOp = Win32Native.AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = masterAlpha,
                AlphaFormat = Win32Native.AC_SRC_ALPHA
            };

            Win32Native.UpdateLayeredWindow(
                _hwnd,
                screenDc,
                ref dstPt,
                ref size,
                memDc,
                ref srcPt,
                0,
                ref blend,
                Win32Native.ULW_ALPHA);
        }
        finally
        {
            Win32Native.SelectObject(memDc, oldObj);
            Win32Native.DeleteObject(dib);
            Win32Native.DeleteDC(memDc);
            Win32Native.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private void DrawCompactLiquidGlass(byte* px)
    {
        float bodyW = 360f;
        float bodyH = 70f;
        float bodyCenterX = PadDip + bodyW * 0.5f;
        float bodyCenterY = PadDip + bodyH * 0.5f;
        float halfW = bodyW * 0.5f;
        float halfH = bodyH * 0.5f;
        float cornerR = 35f; // True full semicircular Capsule

        bool isInputHud = _hudType == HudType.InputSource;
        float frac = Math.Clamp(_displayedValue / 100f, 0f, 1f);
        string badgeLabel = isInputHud ? _inputBadgeLabel : $"{(int)MathF.Round(_displayedValue)}%";

        // Pre-render supersampled text alpha masks
        using var titleMask = RenderTextMask(_titleText, 12.5f, 600, maxDipW: isInputHud ? 230f : 256f);
        using var pctMask = RenderTextMask(badgeLabel, 11.2f, 600, maxDipW: isInputHud ? 86f : 60f);
        using var actionMask = isInputHud
            ? RenderTextMask($"切换信号源 → {_inputTargetLabel}", 12.2f, 600, maxDipW: 286f)
            : new TextAlphaMask(Array.Empty<byte>(), 0, 0, 0f, 0f);

        // Badge geometry (right-aligned pill)
        float badgePadX = 9.5f;
        float badgeW = MathF.Max(isInputHud ? 54f : 42f, pctMask.DipWidth + badgePadX * 2f);
        float badgeH = 20f;
        float badgeRight = PadDip + bodyW - 22f;
        float badgeCenterX = badgeRight - badgeW * 0.5f;
        float badgeCenterY = PadDip + 22.5f;

        // Progress bar geometry
        float barLeft = PadDip + 45f;
        float barRight = PadDip + bodyW - 45f;
        float barCenterY = PadDip + 47.5f;
        float barLen = barRight - barLeft;
        float barFillEnd = barLeft + barLen * frac;

        // Left & right SF vector icon centers
        float leftIconX = PadDip + 26.5f;
        float rightIconX = PadDip + bodyW - 26.5f;
        float iconY = barCenterY;

        RenderGlassBase(px, bodyCenterX, bodyCenterY, halfW, halfH, cornerR, isSquircle: false);

        // Draw badge pill + warm progress groove/fill (or input-switch arrow icon) + SF vector icons
        for (int py = 0; py < _winH; py++)
        {
            float yDip = py / _scale;
            for (int pxx = 0; pxx < _winW; pxx++)
            {
                float xDip = pxx / _scale;
                float dBody = SdRoundedBox(xDip - bodyCenterX, yDip - bodyCenterY, halfW, halfH, cornerR);
                if (dBody > 1f) continue;

                int idx = (py * _winW + pxx) * 4;

                // 1. Frosted pill badge
                float dBadge = SdRoundedBox(xDip - badgeCenterX, yDip - badgeCenterY, badgeW * 0.5f, badgeH * 0.5f, badgeH * 0.5f);
                if (dBadge < 1f)
                {
                    float fillCov = Math.Clamp(0.5f - dBadge * _scale, 0f, 1f);
                    BlendPremul(px + idx, 255f, 255f, 255f, fillCov * 0.16f);
                    float rimCov = Math.Clamp(0.7f - MathF.Abs(dBadge + 0.35f) * _scale, 0f, 1f);
                    BlendPremul(px + idx, 255f, 255f, 255f, rimCov * 0.14f);
                }

                if (isInputHud)
                {
                    float dArrow = SdInputSwitchArrows(xDip - leftIconX, yDip - iconY, 1.05f);
                    if (dArrow < 1f)
                    {
                        float cov = Math.Clamp(0.5f - dArrow * _scale, 0f, 1f);
                        BlendPremul(px + idx, 245f, 184f, 46f, cov * 0.95f);
                    }
                    continue;
                }

                // 2. Progress groove
                float dGroove = SdCapsule(xDip, yDip, barLeft + 2.75f, barCenterY, barRight - 2.75f, barCenterY) - 2.75f;
                if (dGroove < 1f)
                {
                    float gCov = Math.Clamp(0.5f - dGroove * _scale, 0f, 1f);
                    BlendPremul(px + idx, 255f, 255f, 255f, gCov * 0.15f);
                }

                // 3. Progress active warm glow + gradient fill
                if (frac > 0.005f)
                {
                    float fillCapStart = barLeft + 2.75f;
                    float fillCapEnd = MathF.Max(fillCapStart, barFillEnd - 2.75f);
                    float dFill = SdCapsule(xDip, yDip, fillCapStart, barCenterY, fillCapEnd, barCenterY) - 2.75f;

                    if (dFill > 0f && dFill < 6f)
                    {
                        float glow = MathF.Exp(-(dFill * dFill) / 8f) * 0.16f;
                        BlendPremul(px + idx, 244f, 175f, 44f, glow);
                    }
                    if (dFill < 1f)
                    {
                        float fCov = Math.Clamp(0.5f - dFill * _scale, 0f, 1f);
                        float tGrad = Math.Clamp((xDip - barLeft) / MathF.Max(1f, barLen), 0f, 1f);
                        float r = 230f + (247f - 230f) * tGrad;
                        float g = 112f + (192f - 112f) * tGrad;
                        float b = 22f + (48f - 22f) * tGrad;
                        BlendPremul(px + idx, r, g, b, fCov * 0.98f);
                    }
                }

                // 4. Left & right Apple SF filled icons
                float dLeft = _hudType == HudType.Brightness
                    ? SdSunMinFill(xDip - leftIconX, yDip - iconY, 1.0f)
                    : SdSpeakerFill(xDip - leftIconX, yDip - iconY, 1.0f, waveCount: 0);
                if (dLeft < 1f)
                {
                    float cov = Math.Clamp(0.5f - dLeft * _scale, 0f, 1f);
                    BlendPremul(px + idx, 255f, 255f, 255f, cov * 0.78f);
                }

                float dRight = _hudType == HudType.Brightness
                    ? SdSunMaxFill(xDip - rightIconX, yDip - iconY, 1.0f)
                    : SdSpeakerFill(xDip - rightIconX, yDip - iconY, 1.0f, waveCount: 3);
                if (dRight < 1f)
                {
                    float cov = Math.Clamp(0.5f - dRight * _scale, 0f, 1f);
                    BlendPremul(px + idx, 255f, 255f, 255f, cov * 0.90f);
                }
            }
        }

        // Composite crisp supersampled text
        float titleX = PadDip + 22f;
        float titleY = badgeCenterY - titleMask.DipHeight * 0.5f;
        CompositeTextMask(px, titleMask, titleX, titleY, 255f, 255f, 255f, 0.94f);

        float pctX = badgeCenterX - pctMask.DipWidth * 0.5f;
        float pctY = badgeCenterY - pctMask.DipHeight * 0.5f;
        CompositeTextMask(px, pctMask, pctX, pctY, 255f, 255f, 255f, 0.98f);

        if (isInputHud && actionMask.PixelWidth > 0)
        {
            float actionX = PadDip + 45f;
            float actionY = barCenterY - actionMask.DipHeight * 0.5f;
            CompositeTextMask(px, actionMask, actionX, actionY, 255f, 255f, 255f, 0.92f);
        }
    }

    private void DrawClassicLiquidGlass(byte* px)
    {
        float bodyW = 196f;
        float bodyH = 196f;
        float bodyCenterX = PadDip + bodyW * 0.5f;
        float bodyCenterY = PadDip + bodyH * 0.5f;
        float halfW = bodyW * 0.5f;
        float halfH = bodyH * 0.5f;
        float cornerR = 40f;

        bool isInputHud = _hudType == HudType.InputSource;
        float frac = Math.Clamp(_displayedValue / 100f, 0f, 1f);
        int intVal = (int)MathF.Round(_displayedValue);
        string primaryLabel = isInputHud ? _inputTargetLabel : $"{intVal}%";

        using var pctMask = RenderTextMask(primaryLabel, isInputHud ? 17.5f : 26f, 600, maxDipW: isInputHud ? 168f : 150f);
        using var subMask = isInputHud
            ? RenderTextMask($"VCP 0x60 · {_inputBadgeLabel}", 11.2f, 600, maxDipW: 168f)
            : new TextAlphaMask(Array.Empty<byte>(), 0, 0, 0f, 0f);

        float iconCenterX = bodyCenterX;
        float iconCenterY = PadDip + 62f;
        float barLeft = PadDip + 26f;
        float barRight = PadDip + bodyW - 26f;
        float barCenterY = PadDip + 160f;
        float barLen = barRight - barLeft;
        float barFillEnd = barLeft + barLen * frac;

        RenderGlassBase(px, bodyCenterX, bodyCenterY, halfW, halfH, cornerR, isSquircle: true);

        for (int py = 0; py < _winH; py++)
        {
            float yDip = py / _scale;
            for (int pxx = 0; pxx < _winW; pxx++)
            {
                float xDip = pxx / _scale;
                float dBody = SdSquircle(xDip - bodyCenterX, yDip - bodyCenterY, halfW, halfH, cornerR);
                if (dBody > 1f) continue;

                int idx = (py * _winW + pxx) * 4;

                // Hero warm-gold icon
                float dHero = EvaluateClassicHeroIcon(xDip - iconCenterX, yDip - iconCenterY, intVal);
                if (dHero < 1f)
                {
                    float cov = Math.Clamp(0.5f - dHero * _scale, 0f, 1f);
                    float tv = Math.Clamp((yDip - (iconCenterY - 22f)) / 44f, 0f, 1f);
                    float r = 247f + (229f - 247f) * tv;
                    float g = 195f + (111f - 195f) * tv;
                    float b = 49f + (23f - 49f) * tv;
                    BlendPremul(px + idx, r, g, b, cov * 0.98f);
                }

                if (isInputHud) continue;

                // Groove & warm-gold fill bar
                float dGroove = SdCapsule(xDip, yDip, barLeft + 3f, barCenterY, barRight - 3f, barCenterY) - 3f;
                if (dGroove < 1f)
                {
                    float gCov = Math.Clamp(0.5f - dGroove * _scale, 0f, 1f);
                    BlendPremul(px + idx, 255f, 255f, 255f, gCov * 0.16f);
                }

                if (frac > 0.005f)
                {
                    float fillCapStart = barLeft + 3f;
                    float fillCapEnd = MathF.Max(fillCapStart, barFillEnd - 3f);
                    float dFill = SdCapsule(xDip, yDip, fillCapStart, barCenterY, fillCapEnd, barCenterY) - 3f;
                    if (dFill > 0f && dFill < 6f)
                    {
                        float glow = MathF.Exp(-(dFill * dFill) / 8f) * 0.16f;
                        BlendPremul(px + idx, 244f, 175f, 44f, glow);
                    }
                    if (dFill < 1f)
                    {
                        float fCov = Math.Clamp(0.5f - dFill * _scale, 0f, 1f);
                        float tGrad = Math.Clamp((xDip - barLeft) / MathF.Max(1f, barLen), 0f, 1f);
                        float r = 230f + (247f - 230f) * tGrad;
                        float g = 112f + (192f - 112f) * tGrad;
                        float b = 22f + (48f - 22f) * tGrad;
                        BlendPremul(px + idx, r, g, b, fCov * 0.98f);
                    }
                }
            }
        }

        if (isInputHud)
        {
            float pctX = bodyCenterX - pctMask.DipWidth * 0.5f;
            float pctY = PadDip + 120f - pctMask.DipHeight * 0.5f;
            CompositeTextMask(px, pctMask, pctX, pctY, 255f, 255f, 255f, 0.96f);

            if (subMask.PixelWidth > 0)
            {
                float subX = bodyCenterX - subMask.DipWidth * 0.5f;
                float subY = PadDip + 154f - subMask.DipHeight * 0.5f;
                CompositeTextMask(px, subMask, subX, subY, 255f, 255f, 255f, 0.70f);
            }
        }
        else
        {
            float pctX = bodyCenterX - pctMask.DipWidth * 0.5f;
            float pctY = PadDip + 114f - pctMask.DipHeight * 0.5f;
            CompositeTextMask(px, pctMask, pctX, pctY, 255f, 255f, 255f, 0.96f);
        }
    }

    private float EvaluateClassicHeroIcon(float dx, float dy, int value)
    {
        if (_hudType == HudType.InputSource)
        {
            return SdInputSwitchArrows(dx, dy, 2.45f);
        }
        if (_hudType == HudType.Volume)
        {
            if (value <= 0) return SdSpeakerMuteFill(dx, dy, 2.5f);
            int waves = value <= 33 ? 1 : (value <= 66 ? 2 : 3);
            return SdSpeakerFill(dx, dy, 2.5f, waves);
        }

        if (value <= 0) return SdMoonFill(dx, dy, 2.5f);
        if (value <= 25) return SdSunMinFill(dx, dy, 2.7f);
        return SdSunMaxFill(dx, dy, 2.7f);
    }

    private void RenderGlassBase(byte* px, float cx, float cy, float halfW, float halfH, float cornerR, bool isSquircle)
    {
        const float rimRefractionBandDip = 11f;
        float shadowYOffset = 4.5f;

        for (int py = 0; py < _winH; py++)
        {
            float yDip = py / _scale;
            for (int pxx = 0; pxx < _winW; pxx++)
            {
                float xDip = pxx / _scale;
                float d = isSquircle
                    ? SdSquircle(xDip - cx, yDip - cy, halfW, halfH, cornerR)
                    : SdRoundedBox(xDip - cx, yDip - cy, halfW, halfH, cornerR);

                int idx = (py * _winW + pxx) * 4;

                if (d > 1.0f)
                {
                    // Soft ambient drop shadow
                    float dShadow = isSquircle
                        ? SdSquircle(xDip - cx, yDip - (cy + shadowYOffset), halfW, halfH, cornerR)
                        : SdRoundedBox(xDip - cx, yDip - (cy + shadowYOffset), halfW, halfH, cornerR);

                    if (dShadow > 0f && dShadow < 19f)
                    {
                        float shadowAlpha = MathF.Exp(-(dShadow * dShadow) / (2f * 7.2f * 7.2f)) * 0.36f;
                        px[idx + 0] = 0;
                        px[idx + 1] = 0;
                        px[idx + 2] = 0;
                        px[idx + 3] = (byte)MathF.Round(shadowAlpha * 255f);
                    }
                    else
                    {
                        px[idx + 0] = 0;
                        px[idx + 1] = 0;
                        px[idx + 2] = 0;
                        px[idx + 3] = 0;
                    }
                    continue;
                }

                // Inside or on anti-aliased boundary of glass body
                float bodyCov = Math.Clamp(0.5f - d * _scale, 0f, 1f);

                // Compute optical refraction offset near rim
                float sampleX = pxx;
                float sampleY = py;
                float nx = 0f, ny = 0f;
                if (d > -rimRefractionBandDip)
                {
                    float eps = 0.35f;
                    float dx1 = isSquircle
                        ? SdSquircle(xDip + eps - cx, yDip - cy, halfW, halfH, cornerR) - SdSquircle(xDip - eps - cx, yDip - cy, halfW, halfH, cornerR)
                        : SdRoundedBox(xDip + eps - cx, yDip - cy, halfW, halfH, cornerR) - SdRoundedBox(xDip - eps - cx, yDip - cy, halfW, halfH, cornerR);
                    float dy1 = isSquircle
                        ? SdSquircle(xDip - cx, yDip + eps - cy, halfW, halfH, cornerR) - SdSquircle(xDip - cx, yDip - eps - cy, halfW, halfH, cornerR)
                        : SdRoundedBox(xDip - cx, yDip + eps - cy, halfW, halfH, cornerR) - SdRoundedBox(xDip - cx, yDip - eps - cy, halfW, halfH, cornerR);
                    float gLen = MathF.Sqrt(dx1 * dx1 + dy1 * dy1);
                    if (gLen > 1e-5f)
                    {
                        nx = dx1 / gLen;
                        ny = dy1 / gLen;
                        float lensT = Math.Clamp(1f + d / rimRefractionBandDip, 0f, 1f);
                        float displacePx = lensT * lensT * lensT * 10f * _scale;
                        sampleX = pxx - nx * displacePx;
                        sampleY = py - ny * displacePx;
                    }
                }

                SampleBlurredBackdrop(sampleX, sampleY, out float bgR, out float bgG, out float bgB);

                // Boost vibrancy & mix with deep smoked darkAqua glass
                BoostSaturation(ref bgR, ref bgG, ref bgB, 1.28f);
                float vertT = Math.Clamp((yDip - (cy - halfH)) / (halfH * 2f), 0f, 1f);
                float tintMix = 0.56f + vertT * 0.08f;
                float glassR = bgR * (1f - tintMix) + 18f * tintMix;
                float glassG = bgG * (1f - tintMix) + 19f * tintMix;
                float glassB = bgB * (1f - tintMix) + 25f * tintMix;

                // Subtle top inner glass specular sheen
                float sheen = MathF.Max(0f, 1f - vertT * 2.2f) * 14f;
                glassR = MathF.Min(255f, glassR + sheen);
                glassG = MathF.Min(255f, glassG + sheen);
                glassB = MathF.Min(255f, glassB + sheen);

                // Directional Fresnel specular rim (brighter top-left & caustic bottom-right)
                float rimMask = Math.Clamp(0.75f - MathF.Abs(d + 0.55f) * _scale, 0f, 1f);
                if (rimMask > 0f)
                {
                    float diag = (-nx * 0.65f - ny * 0.75f);
                    float rimAlpha = diag > 0f
                        ? 0.18f + diag * 0.30f
                        : 0.14f + MathF.Max(0f, -diag - 0.15f) * 0.16f;
                    float blendR = rimMask * rimAlpha;
                    glassR = glassR * (1f - blendR) + 255f * blendR;
                    glassG = glassG * (1f - blendR) + 255f * blendR;
                    glassB = glassB * (1f - blendR) + 255f * blendR;
                }

                // Slight outer soft feather if bodyCov < 1 on shadow blend
                float finalAlpha = bodyCov * 0.94f;
                px[idx + 0] = (byte)MathF.Round(Math.Clamp(glassB * finalAlpha, 0f, 255f));
                px[idx + 1] = (byte)MathF.Round(Math.Clamp(glassG * finalAlpha, 0f, 255f));
                px[idx + 2] = (byte)MathF.Round(Math.Clamp(glassR * finalAlpha, 0f, 255f));
                px[idx + 3] = (byte)MathF.Round(Math.Clamp(finalAlpha * 255f, 0f, 255f));
            }
        }
    }

    private void SampleBlurredBackdrop(float xPx, float yPx, out float r, out float g, out float b)
    {
        if (!_hasCapturedBackdrop || _blurredBg == null || _bgHalfW <= 0 || _bgHalfH <= 0)
        {
            r = 26f;
            g = 28f;
            b = 35f;
            return;
        }

        float hx = Math.Clamp(xPx * 0.5f, 0f, _bgHalfW - 1.001f);
        float hy = Math.Clamp(yPx * 0.5f, 0f, _bgHalfH - 1.001f);
        int x0 = (int)hx;
        int y0 = (int)hy;
        int x1 = Math.Min(_bgHalfW - 1, x0 + 1);
        int y1 = Math.Min(_bgHalfH - 1, y0 + 1);
        float fx = hx - x0;
        float fy = hy - y0;

        int i00 = (y0 * _bgHalfW + x0) * 3;
        int i10 = (y0 * _bgHalfW + x1) * 3;
        int i01 = (y1 * _bgHalfW + x0) * 3;
        int i11 = (y1 * _bgHalfW + x1) * 3;

        float w00 = (1f - fx) * (1f - fy);
        float w10 = fx * (1f - fy);
        float w01 = (1f - fx) * fy;
        float w11 = fx * fy;

        b = _blurredBg[i00 + 0] * w00 + _blurredBg[i10 + 0] * w10 + _blurredBg[i01 + 0] * w01 + _blurredBg[i11 + 0] * w11;
        g = _blurredBg[i00 + 1] * w00 + _blurredBg[i10 + 1] * w10 + _blurredBg[i01 + 1] * w01 + _blurredBg[i11 + 1] * w11;
        r = _blurredBg[i00 + 2] * w00 + _blurredBg[i10 + 2] * w10 + _blurredBg[i01 + 2] * w01 + _blurredBg[i11 + 2] * w11;
    }

    private static void BoostSaturation(ref float r, ref float g, ref float b, float factor)
    {
        float lum = 0.299f * r + 0.587f * g + 0.114f * b;
        r = Math.Clamp(lum + (r - lum) * factor, 0f, 255f);
        g = Math.Clamp(lum + (g - lum) * factor, 0f, 255f);
        b = Math.Clamp(lum + (b - lum) * factor, 0f, 255f);
    }

    private static void BlendPremul(byte* dst, float sr, float sg, float sb, float sa)
    {
        sa = Math.Clamp(sa, 0f, 1f);
        if (sa <= 0.001f) return;

        float db = dst[0] / 255f;
        float dg = dst[1] / 255f;
        float dr = dst[2] / 255f;
        float da = dst[3] / 255f;

        float inv = 1f - sa;
        float outR = (sr / 255f) * sa + dr * inv;
        float outG = (sg / 255f) * sa + dg * inv;
        float outB = (sb / 255f) * sa + db * inv;
        float outA = sa + da * inv;

        dst[0] = (byte)MathF.Round(Math.Clamp(outB * 255f, 0f, 255f));
        dst[1] = (byte)MathF.Round(Math.Clamp(outG * 255f, 0f, 255f));
        dst[2] = (byte)MathF.Round(Math.Clamp(outR * 255f, 0f, 255f));
        dst[3] = (byte)MathF.Round(Math.Clamp(outA * 255f, 0f, 255f));
    }

    // ── SDF Primitives & Apple SF-Style Filled Vector Icons ──

    private static float SdRoundedBox(float px, float py, float bx, float by, float r)
    {
        float qx = MathF.Abs(px) - bx + r;
        float qy = MathF.Abs(py) - by + r;
        float outDist = MathF.Sqrt(MathF.Max(qx, 0f) * MathF.Max(qx, 0f) + MathF.Max(qy, 0f) * MathF.Max(qy, 0f));
        float inDist = MathF.Min(MathF.Max(qx, qy), 0f);
        return outDist + inDist - r;
    }

    private static float SdSquircle(float px, float py, float bx, float by, float r)
    {
        // Continuous G2-like Apple squircle approximation via soft Minkowski blend at corners
        float qx = MathF.Abs(px) - bx + r;
        float qy = MathF.Abs(py) - by + r;
        if (qx > 0f && qy > 0f)
        {
            float nx = qx / r;
            float ny = qy / r;
            float p4 = MathF.Pow(nx, 2.7f) + MathF.Pow(ny, 2.7f);
            return (MathF.Pow(p4, 1f / 2.7f) - 1f) * r;
        }
        return MathF.Min(MathF.Max(qx, qy), 0f) + MathF.Max(MathF.Max(qx, qy), 0f) - r;
    }

    private static float SdCapsule(float px, float py, float ax, float ay, float bx, float by)
    {
        float pax = px - ax, pay = py - ay;
        float bax = bx - ax, bay = by - ay;
        float denom = bax * bax + bay * bay;
        float h = denom > 1e-6f ? Math.Clamp((pax * bax + pay * bay) / denom, 0f, 1f) : 0f;
        float dx = pax - bax * h, dy = pay - bay * h;
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    private static float SdCircle(float px, float py, float cx, float cy, float r)
    {
        float dx = px - cx, dy = py - cy;
        return MathF.Sqrt(dx * dx + dy * dy) - r;
    }

    private static float SdSunMinFill(float x, float y, float s)
    {
        float d = SdCircle(x, y, 0f, 0f, 2.45f * s);
        for (int i = 0; i < 8; i++)
        {
            float a = i * (MathF.PI / 4f);
            float c = MathF.Cos(a), sn = MathF.Sin(a);
            float ray = SdCapsule(x, y, c * 4.05f * s, sn * 4.05f * s, c * 5.10f * s, sn * 5.10f * s) - 0.65f * s;
            if (ray < d) d = ray;
        }
        return d;
    }

    private static float SdSunMaxFill(float x, float y, float s)
    {
        float d = SdCircle(x, y, 0f, 0f, 3.05f * s);
        for (int i = 0; i < 8; i++)
        {
            float a = i * (MathF.PI / 4f);
            float c = MathF.Cos(a), sn = MathF.Sin(a);
            float ray = SdCapsule(x, y, c * 4.85f * s, sn * 4.85f * s, c * 6.70f * s, sn * 6.70f * s) - 0.78f * s;
            if (ray < d) d = ray;
        }
        return d;
    }

    private static float SdMoonFill(float x, float y, float s)
    {
        float outer = SdCircle(x, y, 0f, 0f, 6.2f * s);
        float cut = SdCircle(x, y, 2.7f * s, -2.1f * s, 5.1f * s);
        return MathF.Max(outer, -cut);
    }

    private static float SdSpeakerFill(float x, float y, float s, int waveCount)
    {
        float xs = x / s, ys = y / s;
        float offsetX = waveCount == 0 ? 1.5f : 0f;
        float bx = xs - offsetX;

        // Speaker body box + flared horn cone
        float box = SdRoundedBox(bx + 4.3f, ys, 1.8f, 2.2f, 0.7f);
        float cone = SdCone(bx, ys);
        float d = MathF.Min(box, cone);

        for (int w = 1; w <= waveCount; w++)
        {
            float rad = 1.6f + w * 2.1f;
            float ring = MathF.Abs(MathF.Sqrt((bx - 0.2f) * (bx - 0.2f) + ys * ys) - rad) - 0.58f;
            // Clip to front cone (+/- 48 degrees)
            float angleClip = MathF.Abs(ys) - (bx - 0.2f) * 0.95f;
            float arc = MathF.Max(ring, angleClip);
            if (arc < d) d = arc;
        }

        return d * s;
    }

    private static float SdSpeakerMuteFill(float x, float y, float s)
    {
        float dSpk = SdSpeakerFill(x + 1.5f * s, y, s, 0);
        float slash = SdCapsule(x, y, -5.5f * s, -5.5f * s, 6.0f * s, 6.0f * s) - 0.85f * s;
        return MathF.Min(dSpk, slash);
    }

    private static float SdInputSwitchArrows(float x, float y, float s)
    {
        float r = 0.72f * s;
        // Top arrow pointing right
        float topShaft = SdCapsule(x, y, -4.6f * s, -2.4f * s, 3.8f * s, -2.4f * s) - r;
        float topUpWing = SdCapsule(x, y, 1.3f * s, -4.7f * s, 4.6f * s, -2.4f * s) - r;
        float topDnWing = SdCapsule(x, y, 1.3f * s, -0.1f * s, 4.6f * s, -2.4f * s) - r;
        float dTop = MathF.Min(topShaft, MathF.Min(topUpWing, topDnWing));

        // Bottom arrow pointing left
        float botShaft = SdCapsule(x, y, -3.8f * s, 2.4f * s, 4.6f * s, 2.4f * s) - r;
        float botUpWing = SdCapsule(x, y, -1.3f * s, 0.1f * s, -4.6f * s, 2.4f * s) - r;
        float botDnWing = SdCapsule(x, y, -1.3f * s, 4.7f * s, -4.6f * s, 2.4f * s) - r;
        float dBot = MathF.Min(botShaft, MathF.Min(botUpWing, botDnWing));

        return MathF.Min(dTop, dBot);
    }

    private static float SdCone(float x, float y)
    {
        // Trapezoid horn from x=-3.6 (halfH=2.1) to x=-0.3 (halfH=4.6), rounded with r=0.55
        float tx = Math.Clamp((x + 3.4f) / 3.2f, 0f, 1f);
        float halfH = 2.0f + tx * 2.5f;
        float dx = MathF.Max(-3.4f - x, x - (-0.2f));
        float dy = MathF.Abs(y) - halfH;
        float outDist = MathF.Sqrt(MathF.Max(dx, 0f) * MathF.Max(dx, 0f) + MathF.Max(dy, 0f) * MathF.Max(dy, 0f));
        return outDist + MathF.Min(MathF.Max(dx, dy), 0f) - 0.45f;
    }

    // ── 2x Supersampled Text Mask ──

    private sealed class TextAlphaMask : IDisposable
    {
        public byte[] Alpha { get; }
        public int PixelWidth { get; }
        public int PixelHeight { get; }
        public float DipWidth { get; }
        public float DipHeight { get; }

        public TextAlphaMask(byte[] alpha, int pw, int ph, float dw, float dh)
        {
            Alpha = alpha;
            PixelWidth = pw;
            PixelHeight = ph;
            DipWidth = dw;
            DipHeight = dh;
        }

        public void Dispose() { }
    }

    private TextAlphaMask RenderTextMask(string text, float fontSizeDip, int weight, float maxDipW)
    {
        if (string.IsNullOrEmpty(text))
        {
            return new TextAlphaMask(Array.Empty<byte>(), 0, 0, 0f, 0f);
        }

        int fontPx2x = Math.Max(12, (int)MathF.Round(fontSizeDip * _scale * 2f));
        IntPtr screenDc = Win32Native.GetDC(IntPtr.Zero);
        IntPtr memDc = Win32Native.CreateCompatibleDC(screenDc);
        IntPtr font = Win32Native.CreateFontW(
            -fontPx2x, 0, 0, 0, weight, 0, 0, 0,
            1, 0, 0, Win32Native.ANTIALIASED_QUALITY, 0, "Segoe UI Variable Display");

        IntPtr oldFont = Win32Native.SelectObject(memDc, font);
        try
        {
            Win32Native.GetTextExtentPoint32W(memDc, text, text.Length, out var sz);
            int maxPx2x = (int)MathF.Round(maxDipW * _scale * 2f);
            int w2x = Math.Clamp(sz.cx + 4, 2, Math.Max(4, maxPx2x));
            int h2x = Math.Max(2, sz.cy + 2);
            // Round up to even dimensions for clean 2x2 downsample
            if ((w2x & 1) != 0) w2x++;
            if ((h2x & 1) != 0) h2x++;

            var bmi = new Win32Native.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<Win32Native.BITMAPINFOHEADER>(),
                biWidth = w2x,
                biHeight = -h2x,
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0
            };

            IntPtr dib = Win32Native.CreateDIBSection(memDc, ref bmi, 0, out IntPtr bitsPtr, IntPtr.Zero, 0);
            if (dib == IntPtr.Zero || bitsPtr == IntPtr.Zero)
            {
                if (dib != IntPtr.Zero) Win32Native.DeleteObject(dib);
                return new TextAlphaMask(Array.Empty<byte>(), 0, 0, 0f, 0f);
            }

            IntPtr oldBmp = Win32Native.SelectObject(memDc, dib);
            try
            {
                Win32Native.SetBkColor(memDc, 0x00000000);
                Win32Native.SetBkMode(memDc, Win32Native.OPAQUE_BK);
                Win32Native.SetTextColor(memDc, 0x00FFFFFF);
                Win32Native.TextOutW(memDc, 1, 0, text, text.Length);

                byte* raw = (byte*)bitsPtr;
                int pw = w2x / 2;
                int ph = h2x / 2;
                var mask = new byte[pw * ph];

                for (int y = 0; y < ph; y++)
                {
                    int y0 = y * 2;
                    int y1 = y0 + 1;
                    for (int x = 0; x < pw; x++)
                    {
                        int x0 = x * 2;
                        int x1 = x0 + 1;
                        int sum = raw[(y0 * w2x + x0) * 4 + 1]
                            + raw[(y0 * w2x + x1) * 4 + 1]
                            + raw[(y1 * w2x + x0) * 4 + 1]
                            + raw[(y1 * w2x + x1) * 4 + 1];
                        mask[y * pw + x] = (byte)(sum >> 2);
                    }
                }

                return new TextAlphaMask(mask, pw, ph, pw / _scale, ph / _scale);
            }
            finally
            {
                Win32Native.SelectObject(memDc, oldBmp);
                Win32Native.DeleteObject(dib);
            }
        }
        finally
        {
            Win32Native.SelectObject(memDc, oldFont);
            Win32Native.DeleteObject(font);
            Win32Native.DeleteDC(memDc);
            Win32Native.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private void CompositeTextMask(byte* px, TextAlphaMask mask, float xDip, float yDip, float r, float g, float b, float opacity)
    {
        if (mask.PixelWidth <= 0 || mask.PixelHeight <= 0) return;

        int dstX0 = (int)MathF.Round(xDip * _scale);
        int dstY0 = (int)MathF.Round(yDip * _scale);

        for (int sy = 0; sy < mask.PixelHeight; sy++)
        {
            int dy = dstY0 + sy;
            if ((uint)dy >= (uint)_winH) continue;

            for (int sx = 0; sx < mask.PixelWidth; sx++)
            {
                int dx = dstX0 + sx;
                if ((uint)dx >= (uint)_winW) continue;

                byte cov = mask.Alpha[sy * mask.PixelWidth + sx];
                if (cov == 0) continue;

                float a = (cov / 255f) * opacity;
                BlendPremul(px + (dy * _winW + dx) * 4, r, g, b, a);
            }
        }
    }

    private static string ResolveTitle(int screenIndex, HudType type, SettingsModel settings)
    {
        if (type == HudType.Volume)
        {
            return settings.VolumeControlTarget switch
            {
                1 => "系统音量",
                2 => "联动音量",
                3 => "Cary 网络播放器",
                _ => ScreenLocator.GetScreenByIndex(screenIndex)?.FriendlyName ?? $"显示器 {screenIndex}"
            };
        }

        string baseName = ScreenLocator.GetScreenByIndex(screenIndex)?.FriendlyName ?? $"显示器 {screenIndex}";
        return settings.SyncAllDisplaysBrightness ? $"{baseName} · 同步" : baseName;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _animTimer?.Stop();

        if (_hwnd != IntPtr.Zero)
        {
            Win32Native.DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }

        if (_classRegistered)
        {
            Win32Native.UnregisterClassW(WindowClassName, Win32Native.GetModuleHandleW(null));
            _classRegistered = false;
        }
    }
}
