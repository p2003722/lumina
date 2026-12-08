# Lumina 🔆

Lumina (formerly DisplayToolbox) is a beautifully designed, minimalist macOS utility that gives you native-feeling control over your external displays and third-party audio hardware. Built specifically for Apple Silicon and modern macOS environments, Lumina seamlessly bridges the gap between Apple's premium UI aesthetic and fragmented external hardware protocols.

## ✨ Features

- **Native Media Key Interception**: Lumina hooks directly into macOS WindowServer via `CGEventTap`, intercepting your keyboard's native brightness (F1/F2), Launchpad/Mission Control (F3/F4), and volume media keys.
- **Hardware DDC/CI Control**: Effortlessly control the brightness, volume, and input sources (HDMI/USB-C/DP) of external monitors as if they were built-in Apple displays (powered by `m1ddc` under the hood).
- **Cary Audio TCP Integration**: Designed for audiophiles. Directly control Cary Audio network players natively through the Mac's volume keys via direct TCP socket connections.
- **Dynamic Modular Routing**: Easily map your media keys to control specific targets:
  - External Display only
  - Mac Built-in Hardware only
  - Synchronized Dual-Control
  - Cary Audio Network Player
- **Apple-Inspired Floating HUD**: A fully custom-built SwiftUI HUD that pixel-perfectly matches the macOS native bezel overlays (with darkAqua frosted glass), providing instantaneous visual feedback.
- **Zero-Latency Event Throttling**: Includes a robust I2C queue and throttling engine that prevents I2C bus overload while ensuring zero-latency visual UI updates.
- **Third-Party Keyboard Support (Like Keychron)**: Built-in Dual-Track (Double-Check) engine that filters out fake/inconsistent hardware media events, and an alternative `scancode` interceptor for third-party layouts.

## 🛠 Prerequisites

- macOS 12.0+ (Optimized for Apple Silicon / M-series chips).
- [`m1ddc`](https://github.com/waydabber/m1ddc) installed and accessible at `/opt/homebrew/bin/m1ddc` (required for external display control).
- **Accessibility Permissions**: You must grant Lumina "Accessibility" privileges in `System Preferences -> Privacy & Security -> Accessibility` for `CGEventTap` to operate correctly.

## 🚀 Installation & Usage

1. Clone or download this repository.
2. Open `displaytool.xcodeproj` in Xcode.
3. Build and Archive the project.
4. Run the produced `Lumina.app` and grant the required Accessibility permissions.
5. The application will live quietly in your macOS Menu Bar. Click the `display` icon in the Menu Bar to open the quick-access Popover, or right-click to access the Settings Window.

## ⚙️ Configuration & Customization

Lumina offers an advanced, tabbed Settings Panel giving you total control:
- **General**: Customize HUD position, animation delay, and startup behaviors.
- **Display**: Customize the exact VCP Hex codes that `m1ddc` relies on depending on your specific external monitor brand.
- **Audio**: Fine-tune volume stepped transitions, configure custom TCP signals for Cary Audio, and dictate where your volume keys route their signals.
- **Keys**: Interactively map new physical `scancode` bindings or test your system's media key IDs directly in real-time.

## 📝 License

This project is licensed under the MIT License - see the LICENSE file for details.

---
*Crafted for a seamless macOS multi-display experience.*
