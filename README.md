# Lumina 🔆

Lumina（原 DisplayToolbox）是一个面向 **macOS** 与 **Windows** 双平台的极简外设与显示器控制中心，提供统一的控制体验与深色毛玻璃 HUD，无缝连接桌面系统与外接显示器 DDC/CI、音频输出设备以及 Cary Audio 网络播放器。

## 📁 仓库结构

- [`mac/`](mac/README.md) — **macOS 版本**（Swift + AppKit / SwiftUI + Xcode + `CGEventTap` + `m1ddc` + CoreAudio）
- [`win/`](win/README.md) — **Windows 版本**（C# .NET 8 + WinUI 3 + `Dxva2` DDC/CI + WMI + WASAPI + `WH_KEYBOARD_LL`）

## ✨ 跨平台核心能力对比

| 能力模块 | macOS (`mac/`) | Windows (`win/`) |
| :--- | :--- | :--- |
| **UI 框架** | AppKit + SwiftUI (`NSPopover` / `NSPanel`) | WinUI 3 / Windows App SDK + 自定义深色亚克力 + Win32 自适应托盘 |
| **外接显示器 DDC/CI** | `m1ddc` CLI 封装 + 节流队列 | 原生 `dxva2.dll` VCP API + 节流队列（免外部依赖） |
| **内建屏幕背光** | `DisplayServices` | Windows WMI (`WmiMonitorBrightnessMethods`) |
| **按键拦截与录制** | `CGEventTap` + `IOHIDManager` 双轨 | `WH_KEYBOARD_LL` + `Raw Input HID (0x0C)` 双擎拦截 + 原生 OSD 抑制 |
| **系统音频输出管理** | CoreAudio 枚举、监听与默认设备切换 | NAudio WASAPI + `IPolicyConfig` 默认设备切换 |
| **Cary Audio 网络功放** | MPD 协议 TCP 6600 长连接与心跳保活 | MPD 协议 TCP 6600 长连接与心跳保活 |
| **浮动 HUD** | 经典方形 / 紧凑横条（多屏坐标跟随） | Win32 分层液态玻璃渲染（实时背景高斯模糊 + 边缘折射高光） |

## 🚀 快速开始

- **macOS**：进入 [`mac/`](mac/README.md)，使用 Xcode 打开 `mac/displaytool.xcodeproj` 或运行 `mac/install_app.sh`。
- **Windows**：进入 [`win/`](win/README.md)，双击 `win/安装 Lumina.cmd`（或运行 `win/install_app.ps1`）一键编译、安装到本机开始菜单并配置静默开机自启。

## 📝 License

本项目采用 MIT License 开源授权。
