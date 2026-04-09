//
//  main.swift
//  DisplayToolbox
//
//  应用程序入口点。
//
//

import Cocoa

// 创建 NSApplication 单例
let app = NSApplication.shared

// 设置应用激活策略为 accessory（无 Dock 图标，纯状态栏应用）
// 这与 Info.plist 中的 LSUIElement = true 配合使用，双重保险。
app.setActivationPolicy(.accessory)

// 创建并设置 AppDelegate
let delegate = AppDelegate()
app.delegate = delegate

// 启动事件循环（此调用永不返回，直到应用退出）
app.run()
