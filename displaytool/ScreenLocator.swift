//
//  ScreenLocator.swift
//  DisplayToolbox
//
//  核心职责：空间坐标感知引擎。每次媒体键触发时，实时感知鼠标光标的
//  绝对屏幕坐标，遍历所有已连接的物理显示器，判断鼠标当前位于哪个屏幕上，
//  并返回该屏幕对应的 m1ddc 显示器索引。
//
//

import Cocoa

/// 屏幕元数据模型
struct ScreenInfo {
    let index: Int
    let isBuiltin: Bool
    let screenNumber: CGDirectDisplayID
    let localizedName: String
}

/// 空间坐标感知工具类（无状态，所有方法为 static）
enum ScreenLocator {

    /// 获取鼠标当前所在显示器的 m1ddc 索引（1-based）。
    static func currentDisplayIndex() -> Int {
        return currentScreenInfo().index
    }

    /// 获取当前鼠标所在的屏幕详细元数据
    static func currentScreenInfo() -> ScreenInfo {
        let mouseLocation = NSEvent.mouseLocation
        let screens = NSScreen.screens

        for (index, screen) in screens.enumerated() {
            let frame = screen.frame
            if NSPointInRect(mouseLocation, frame) {
                let screenNum = (screen.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? CGDirectDisplayID) ?? 0
                let isBuiltin = CGDisplayIsBuiltin(screenNum) != 0
                return ScreenInfo(
                    index: index + 1,
                    isBuiltin: isBuiltin,
                    screenNumber: screenNum,
                    localizedName: screen.localizedName
                )
            }
        }

        // 默认主屏
        let main = NSScreen.main ?? (screens.first ?? NSScreen())
        let screenNum = (main.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? CGDirectDisplayID) ?? 0
        return ScreenInfo(
            index: 1,
            isBuiltin: CGDisplayIsBuiltin(screenNum) != 0,
            screenNumber: screenNum,
            localizedName: main.localizedName
        )
    }

    /// 判断指定 displayId（1-based）是否为 MacBook 自带内置屏幕
    static func isBuiltinDisplay(displayIndex: Int) -> Bool {
        let screens = NSScreen.screens
        let idx = displayIndex - 1
        guard screens.indices.contains(idx) else { return false }
        let screenNum = (screens[idx].deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? CGDirectDisplayID) ?? 0
        return CGDisplayIsBuiltin(screenNum) != 0
    }

    /// 获取指定 displayId 的 CGDirectDisplayID
    static func screenNumber(for displayIndex: Int) -> CGDirectDisplayID {
        let screens = NSScreen.screens
        let idx = displayIndex - 1
        guard screens.indices.contains(idx) else { return 0 }
        return (screens[idx].deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? CGDirectDisplayID) ?? 0
    }

    /// 获取所有已连接显示器的信息（用于调试和状态栏菜单）
    ///
    /// - Returns: 包含每个显示器索引、分辨率和坐标信息的字符串数组
    static func allDisplayInfo() -> [String] {
        let screens = NSScreen.screens
        return screens.enumerated().map { (index, screen) in
            let frame = screen.frame
            let displayId = index + 1
            let isMain = (screen == NSScreen.main) ? " [主屏幕]" : ""
            let screenNum = (screen.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? CGDirectDisplayID) ?? 0
            let typeDesc = CGDisplayIsBuiltin(screenNum) != 0 ? " [内置显示屏]" : ""
            return "显示器 \(displayId)\(isMain)\(typeDesc): \(Int(frame.width))×\(Int(frame.height)) @ (\(Int(frame.origin.x)), \(Int(frame.origin.y)))"
        }
    }
}
