# Lumina for Windows (C# + WinUI 3)

Windows 10 / 11 原生版本的外设与显示控制中心，使用 **C# (.NET 8) + WinUI 3 (Windows App SDK) + Win32 原生接口** 实现，与 `mac/` 版本保持一致的控制体验与暗色磨砂视觉风格。

## ✨ 核心特性

- **系统托盘与控制中心面板 (`PopoverWindow`)**：自动适配浅色/深色任务栏的 32-bit 矢量图标，左键弹出极简深色 Acrylic 悬浮控制面板，聚焦当前屏幕亮度、单屏/双屏同步切换、音量与系统音频输出切换。
- **双擎快捷键拦截与原生 OSD 抑制 (`WH_KEYBOARD_LL` + `Raw Input HID`)**：支持传统组合键、媒体音量键（`Vol Up/Down/Mute`）与 `LLKHF_INJECTED` 合成键吞噬，并通过 `WM_INPUT` 监听 `HID Consumer (0x0C: 0x6F/0x70)` 捕获外接键盘硬件亮度键，同时在按键响应期间自动隐藏 Windows 原生悬浮框。
- **原生 DDC/CI 与输入源直切**：通过 Windows `Dxva2` Physical Monitor API 直接控制外接显示器亮度（VCP `0x10`）、音量（VCP `0x62`）与输入源（VCP `0x60`）；内置戴尔雷电 4 显示器（如 `DELL U2725QE` 的 `25 / 0x19`）预设，切换前先读取硬件真实激活口并配合 WMI 控制内建屏背光。
- **WASAPI 音频输出与一键切换**：实时监测 Windows 默认音频输出设备，在面板中一键切换默认播放设备，并支持按输出设备自动路由音量目标（外接显示器 DDC / Windows 系统音量 / Cary Audio）。
- **Cary Audio 网络播放器 (TCP/MPD 6600)**：支持长连接保活（TCP KeepAlive + 15 秒心跳 `ping`）、断线重连、休眠唤醒重连及自定义 TCP 命令模板。
- **液态玻璃浮动 HUD (`HudWindow`)**：基于 Win32 `UpdateLayeredWindow` 实时桌面高斯模糊、`Squircle`/`Capsule` 边缘光学折射与高清矢量渲染，支持亮度、音量、输入源切换三类不抢焦提示。

## 📦 一键安装与开机自启

双击 `安装 Lumina.cmd`，或在 PowerShell 中运行：

```powershell
cd win
.\install_app.ps1
```

安装脚本会自动完成以下步骤：
1. 编译自包含 Release x64 版本；
2. 安装至本机用户目录 `%LOCALAPPDATA%\Programs\Lumina\`（与源码目录解耦）；
3. 创建 Windows「开始菜单」快捷方式 **Lumina**；
4. 写入当前用户开机自启注册表项（`--autostart` 静默驻留托盘启动，不弹出面板）。

如需卸载并清理自启项与开始菜单快捷方式，运行：

```powershell
powershell -ExecutionPolicy Bypass -File .\win\install_app.ps1 -Uninstall
```

## 🛠 构建与测试

- Windows 10 (1809+) 或 Windows 11 (x64)
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

```powershell
cd win
.\build.ps1
```

或手动执行构建、单元测试与无损自检：

```powershell
dotnet build win\Lumina.sln -c Release -p:Platform=x64
dotnet test win\Lumina.Tests\Lumina.Tests.csproj -c Release -p:Platform=x64 --no-build
.\win\Lumina\bin\x64\Release\net8.0-windows10.0.19041.0\win-x64\Lumina.exe --self-test
```

## ⚙️ 默认快捷键（可在设置 → 按键中自定义）

| 功能 | 默认快捷键 | 说明 |
| :--- | :--- | :--- |
| 降低 / 增加亮度 | 键盘硬件亮度键 (`HID 0x70` / `0x6F`) | 支持录制任意快捷键；控制当前屏或双屏同步并抑制系统原生亮条 |
| 切换显示器输入源 | `Ctrl + Alt + F4` | 切换前读取显示器当前 `VCP 0x60` 并弹窗提示 |
| 音量增减 / 静音 | 键盘多媒体音量键 (`Vol Up` / `Vol Down` / `Mute`) | 吞噬原生音量事件并路由至当前选定目标 |
