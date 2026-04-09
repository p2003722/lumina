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

/// 空间坐标感知工具类（无状态，所有方法为 static）
enum ScreenLocator {

    /// 获取鼠标当前所在显示器的 m1ddc 索引（1-based）。
    ///
    /// 查找流程：
    /// 1. 获取鼠标在全局坐标系中的绝对位置
    /// 2. 遍历 NSScreen.screens，检查哪个屏幕的 frame 包含鼠标位置
    /// 3. 返回匹配屏幕的索引 + 1（转换为 1-based）
    /// 4. 如果没有匹配（理论上不可能），默认返回 1
    ///
    /// - Returns: 显示器索引（1-based，对应 m1ddc 的 display 参数）
    static func currentDisplayIndex() -> Int {
        let mouseLocation = NSEvent.mouseLocation
        let screens = NSScreen.screens

        let log = ShanghaiLogger.shared
        // log.debug("鼠标绝对坐标: (\(Int(mouseLocation.x)), \(Int(mouseLocation.y))) | 已连接显示器数量: \(screens.count)")

        for (index, screen) in screens.enumerated() {
            let frame = screen.frame

            // NSPointInRect 检查：鼠标坐标是否落在该屏幕的矩形区域内
            // macOS 坐标系是左下角为原点，frame 的 origin 是左下角坐标
            if NSPointInRect(mouseLocation, frame) {
                let displayId = index + 1
                // log.debug("鼠标位于显示器 \(displayId) (frame: \(Int(frame.origin.x)),\(Int(frame.origin.y)) \(Int(frame.width))×\(Int(frame.height)))")
                return displayId
            }
        }

        // 理论上不应该到达这里（鼠标总是在某个屏幕上）
        // 但为了安全，返回默认值 1（主屏幕）
        log.warning("无法确定鼠标所在屏幕，默认返回显示器 1")
        return 1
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
            return "显示器 \(displayId)\(isMain): \(Int(frame.width))×\(Int(frame.height)) @ (\(Int(frame.origin.x)), \(Int(frame.origin.y)))"
        }
    }
}
