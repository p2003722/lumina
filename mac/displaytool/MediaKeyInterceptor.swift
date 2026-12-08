//
//  MediaKeyInterceptor.swift
//  DisplayToolbox
//
//  核心职责：使用 CoreGraphics 底层 CGEventTap 机制，拦截 macOS 系统级别的
//  媒体按键事件（F1 降低亮度、F2 增加亮度、F4 Launchpad），吞噬原生事件
//  并将信号路由至外部回调。
//
//

import Cocoa
import CoreGraphics

/// NX_KEYTYPE 常量定义
/// 这些值来自 IOKit/hidsystem/ev_keymap.h，Swift 无法直接 import 该头文件。
/// 因此我们手动定义这些 magic number。
private enum NxKeyType {
    /// F2 键（增加亮度）对应的 NX_KEYTYPE 值
    static let brightnessUp: Int = 2
    /// F1 键（降低亮度）对应的 NX_KEYTYPE 值
    static let brightnessDown: Int = 3
    /// F3 键（Mission Control）对应的 NX_KEYTYPE 值
    static let missionControl: Int = 2
    /// F4 键（Launchpad）对应的 NX_KEYTYPE 值
    /// 在某些 Mac 机型上可能是 16 或 131
    static let launchpad: Int = 16
    /// F4 Launchpad 备选键码（部分 Apple Silicon Mac 使用）
    static let launchpadAlt: Int = 131
}

/// NX_SYSDEFINED 事件的子类型标识
/// 当 NSEvent.subtype 为此值时，表明该事件包含媒体键/特殊功能键信息。
private let nxSubtypeMediaKey: Int = 8

class MediaKeyInterceptor {

    // MARK: - 回调闭包（由外部绑定）

    /// F1（降低亮度）按下时触发的回调
    var onBrightnessDown: (() -> Void)?

    /// F2（增加亮度）按下时触发的回调
    var onBrightnessUp: (() -> Void)?

    /// F4（Launchpad）按下时触发的回调，被我们征用为"切换输入源"
    var onLaunchpad: (() -> Void)?

    // MARK: - 音量键回调 (Toolbox 升级)
    var onVolumeUp: (() -> Void)?
    var onVolumeDown: (() -> Void)?
    var onVolumeMute: (() -> Void)?

    // MARK: - 内部状态

    // MARK: - 公开静态属性
    
    /// 当 App 主动向系统注入媒体键时，设置为 true。
    /// 拦截器侦测到此标志位为 true 时，直接放行，防止死循环。
    static var isInjectingSystemEvent = false

    /// CGEventTap 的 Mach Port 引用，持有以便在 stop() 时释放
    /// 使用 fileprivate 而非 private，因为文件级 C 回调函数需要访问此属性
    fileprivate var eventTap: CFMachPort?

    /// RunLoop 事件源引用
    private var runLoopSource: CFRunLoopSource?

    /// 上海时区日志器
    /// 使用 fileprivate 而非 private，因为文件级 C 回调函数需要访问此属性
    fileprivate let log = ShanghaiLogger.shared

    // MARK: - 公开方法

    /// 启动底层事件拦截器。
    ///
    /// 完整流程：
    /// 1. 调用 CGEventTapCreate 创建一个 session 级别的 passive tap
    /// 2. 将 Mach Port 包装为 CFRunLoopSource
    /// 3. 注入当前线程的 RunLoop（main RunLoop）
    /// 4. 启用 tap
    ///
    /// 重要前置条件：
    /// - 应用必须在【系统偏好设置 → 隐私与安全性 → 辅助功能】中被授权
    /// - App Sandbox 必须关闭（CGEventTap 不兼容沙箱）
    /// - 如果未授权，CGEventTapCreate 会返回 nil
    func start() {
        log.info("Creating CGEventTap (cgSessionEventTap)...")

        // ================================================================
        //  CGEventTapCreate 参数详解（极其重要的底层 API）:
        //
        //  参数 1: tap 位置
        //    - .cghidEventTap: HID 驱动层，最底层但限制最多
        //    - .cgSessionEventTap: 用户会话层，安全且够底层
        //
        //  参数 2: tap 放置位置
        //    - .headInsertEventTap: 插入到事件处理链的头部（最先执行）
        //    - .tailAppendEventTap: 追加到尾部
        //    我们使用 headInsert 确保在系统处理之前拦截。
        //
        //  参数 3: 事件类型
        //    - .listenOnly: 只读监听，不能修改或吞噬事件
        //    - .defaultTap: 可以修改事件，return nil 即可吞噬
        //    我们必须使用 defaultTap 才能吞噬事件！
        //
        //  参数 4: 感兴趣的事件掩码
        //    - 我们监听 NSEvent.EventType.systemDefined，对应
        //      CGEventType(rawValue: 14)，即 NX_SYSDEFINED。
        //    - 使用位移运算生成掩码：1 << 14 = 16384
        //
        //  参数 5: 回调函数
        //    - C 函数指针，签名为:
        //      (CGEventTapProxy, CGEventType, CGEvent, UnsafeMutableRawPointer?) -> Unmanaged<CGEvent>?
        //    - return nil 表示吞噬事件，return Unmanaged.passRetained(event) 表示放行
        //
        //  参数 6: userInfo
        //    - 传入 self 的非托管指针，在 C 回调中恢复为 Swift 对象
        // ================================================================

        // 将 self 转换为非托管原始指针，供 C 回调使用
        // 使用 passUnretained 是因为 self (MediaKeyInterceptor) 的生命周期
        // 由 AppDelegate 管理，不需要额外的引用计数。如果使用 passRetained
        // 会导致引用计数泄漏。
        let selfPointer = Unmanaged.passUnretained(self).toOpaque()

        // 监听两种事件类型：
        // 1. NX_SYSDEFINED (CGEventType 14) — Apple 原生媒体键
        // 2. keyDown (CGEventType 10) — Keychron 等第三方键盘的功能键
        let systemDefinedMask: CGEventMask = 1 << 14
        let keyDownMask: CGEventMask = 1 << CGEventType.keyDown.rawValue
        let keyUpMask: CGEventMask = 1 << CGEventType.keyUp.rawValue
        let combinedMask = systemDefinedMask | keyDownMask | keyUpMask

        guard let tap = CGEvent.tapCreate(
            tap: .cgSessionEventTap,
            place: .headInsertEventTap,
            options: .defaultTap,
            eventsOfInterest: combinedMask,
            callback: mediaKeyCallback,
            userInfo: selfPointer
        ) else {
            log.error("CGEventTapCreate 失败！")
            log.error("请确认已在【系统偏好设置 → 隐私与安全性 → 辅助功能】中授权本应用。")
            log.error("同时确认 App Sandbox 已关闭。")

            // 弹出系统授权提示对话框
            showAccessibilityAlert()
            return
        }

        self.eventTap = tap
        log.info("CGEventTap created.")

        // 将 Mach Port 包装为 CFRunLoopSource 并注入 main RunLoop
        let source = CFMachPortCreateRunLoopSource(kCFAllocatorDefault, tap, 0)
        self.runLoopSource = source
        CFRunLoopAddSource(CFRunLoopGetMain(), source, .commonModes)

        // 确保 tap 处于启用状态
        CGEvent.tapEnable(tap: tap, enable: true)

        log.info("CGEventTap active in Main RunLoop.")
    }

    /// 停止事件拦截，释放系统资源。
    func stop() {
        if let tap = eventTap {
            CGEvent.tapEnable(tap: tap, enable: false)
            log.info("CGEventTap disabled.")
        }

        if let source = runLoopSource {
            CFRunLoopRemoveSource(CFRunLoopGetMain(), source, .commonModes)
            log.info("RunLoopSource removed.")
        }

        eventTap = nil
        runLoopSource = nil
        log.info("CGEventTap resources released.")
    }

    // MARK: - 底层事件解析引擎

    /// 解析 NX_SYSDEFINED 事件，提取媒体键信息并执行路由。
    ///
    /// - Parameter event: 原始 CGEvent
    /// - Returns: 如果是我们关心的媒体键，返回 true（调用方应吞噬事件）；
    ///            否则返回 false（调用方应放行事件）。
    ///
    /// ┌────────────────────────────────────────────────────────────┐
    /// │  data1 位布局解析（核心中的核心）:                           │
    /// │                                                            │
    /// │  data1 是一个 32 位整数，编码了以下信息：                     │
    /// │                                                            │
    /// │  高16位 (bit 31-16): NX_KEYTYPE 键码                       │
    /// │    → (data1 & 0xFFFF0000) >> 16                            │
    /// │    → 例如: 2 = 亮度增加, 3 = 亮度降低, 16 = Launchpad      │
    /// │                                                            │
    /// │  低16位 (bit 15-0): 标志位组合                              │
    /// │    → keyFlags = data1 & 0x0000FFFF                         │
    /// │    → 其中 bit 11-8 编码按键状态:                            │
    /// │      → keyState = (keyFlags & 0xFF00) >> 8                 │
    /// │      → 0x0A (十进制10) = 按键按下 (key down)               │
    /// │      → 0x0B (十进制11) = 按键抬起 (key up)                 │
    /// │    → bit 0: 重复标志 (1 = 长按重复触发)                    │
    /// │                                                            │
    /// │  我们只在 keyDown (0x0A) 时触发动作，忽略 keyUp 和 repeat。 │
    /// └────────────────────────────────────────────────────────────┘
    func handleMediaKeyEvent(_ event: CGEvent) -> Bool {
        if Self.isInjectingSystemEvent {
            return false // 主动注入的事件直接放行
        }

        // 将底层 CGEvent 桥接为 NSEvent 以便读取 subtype 和 data1
        // 这里使用 NSEvent(cgEvent:) 构造器，它不会消耗 CGEvent 的所有权
        guard let nsEvent = NSEvent(cgEvent: event) else {
            return false
        }

        // 检查子类型是否为媒体键事件
        guard nsEvent.subtype.rawValue == nxSubtypeMediaKey else {
            return false
        }

        let debugData1 = nsEvent.data1
        let debugKeyCode = (debugData1 & 0xFFFF0000) >> 16
        let debugFlags = debugData1 & 0x0000FFFF
        let debugState = (debugFlags & 0xFF00) >> 8
        // log.debug("媒体键事件: keyCode=\(debugKeyCode) state=0x\(String(debugState, radix: 16)) flags=0x\(String(debugFlags, radix: 16))")

        let data1 = nsEvent.data1

        // ================================================================
        //  从 data1 中提取 keyCode（NX_KEYTYPE）
        //
        //  data1 的高 16 位存储了按键类型码。
        //  通过与 0xFFFF0000 进行位与运算，清零低 16 位，
        //  然后右移 16 位得到实际的 keyCode 值。
        //
        //  示例：
        //  假设 data1 = 0x00030A00
        //  data1 & 0xFFFF0000 = 0x00030000
        //  >> 16 = 0x0003 = 3 (NX_KEYTYPE_BRIGHTNESS_DOWN, 即 F1)
        // ================================================================
        let keyCode = (data1 & 0xFFFF0000) >> 16

        // ================================================================
        //  从 data1 中提取按键状态（keyDown / keyUp）
        //
        //  低 16 位中的 bit 11-8 编码了按键的物理状态。
        //  先用 0x0000FFFF 掩码提取低 16 位，
        //  再用 0xFF00 掩码提取 bit 15-8，右移 8 位得到状态码。
        //
        //  0x0A (10) = 按键按下
        //  0x0B (11) = 按键抬起
        //
        //  示例：
        //  假设 data1 的低16位 = 0x0A00
        //  0x0A00 & 0xFF00 = 0x0A00
        //  >> 8 = 0x0A = 10 (按键按下)
        // ================================================================
        let keyFlags = data1 & 0x0000FFFF
        let keyState = (keyFlags & 0xFF00) >> 8

        // 仅在按键按下（keyDown, state == 0x0A）时触发动作
        // 忽略 keyUp (0x0B) 防止重复触发
        let isKeyDown = keyState == 0x0A

        // 🔴 录制模式：通过 Notification 发送捕获数据，并吞噬按键
        if SettingsModel.shared.isRecordingKey {
            if isKeyDown {
                DispatchQueue.main.async {
                    NotificationCenter.default.post(
                        name: NSNotification.Name("KeyRecorderCaptured"),
                        object: nil,
                        userInfo: ["type": "media", "code": Int(keyCode)]
                    )
                }
            }
            return true
        }

        guard isKeyDown else {
            // 即使是 keyUp，如果是我们关心的键也要吞噬，
            // 防止系统在 keyUp 时触发原生行为
            return isTargetKeyCode(Int(keyCode))
        }

        // 根据 keyCode 路由到对应的回调
        // 从 SettingsModel 动态读取按键绑定，支持用户自定义
        let settings = SettingsModel.shared

        if keyCode == settings.keyBrightnessDown && settings.interceptF1F2 {
            guard PhysicalKeyMonitor.shared.isRecentMediaKey() else { return true }
            // log.info("MediaKey: 亮度降低 (keyCode=\(keyCode))")
            onBrightnessDown?()
            return true
        }

        if keyCode == settings.keyBrightnessUp && settings.interceptF1F2 {
            guard PhysicalKeyMonitor.shared.isRecentMediaKey() else { return true }
            // log.info("MediaKey: 亮度增加 (keyCode=\(keyCode))")
            onBrightnessUp?()
            return true
        }

        // Launchpad / 切换信号源键
        if keyCode == settings.keyInputSwitch && settings.interceptF4 {
            guard PhysicalKeyMonitor.shared.isRecentMediaKey() else { return true }
            // log.info("MediaKey: 切换输入源 (keyCode=\(keyCode))")
            onLaunchpad?()
            return true
        }
        
        // 音量增加键
        if keyCode == settings.keyVolumeUp && settings.interceptVolume {
            guard PhysicalKeyMonitor.shared.isRecentMediaKey() else { return true }
            // log.info("MediaKey: 音量增加 (keyCode=\(keyCode))")
            onVolumeUp?()
            return true
        }
        
        // 音量降低键
        if keyCode == settings.keyVolumeDown && settings.interceptVolume {
            guard PhysicalKeyMonitor.shared.isRecentMediaKey() else { return true }
            // log.info("MediaKey: 音量降低 (keyCode=\(keyCode))")
            onVolumeDown?()
            return true
        }
        
        // 静音键
        if keyCode == settings.keyVolumeMute && settings.interceptVolume {
            guard PhysicalKeyMonitor.shared.isRecentMediaKey() else { return true }
            // log.info("MediaKey: 静音切换 (keyCode=\(keyCode))")
            onVolumeMute?()
            return true
        }

        if settings.debugMode {
            log.debug("未匹配的媒体键 keyCode=\(keyCode)，已放行。")
        }
        return false
    }

    // MARK: - 键盘事件处理（Keychron 等第三方键盘）

    /// Keychron 等第三方键盘的功能键可能作为标准键盘事件发送，
    /// 而非 NX_SYSDEFINED 媒体键事件。此方法捕获这些键盘扫描码。
    ///
    /// 已知 macOS 扫描码（CGEvent.getIntegerValueField(.keyboardEventKeycode)）:
    ///   160 = Mission Control (F3)
    ///   131 = Launchpad (F4)  — 与 NxKeyType 131 不同，这是键盘 scancode
    ///   144 = Brightness Down (F1)
    ///   145 = Brightness Up (F2)
    ///   107 = Brightness Down alt
    ///   113 = Brightness Up alt
    ///
    /// 注意：普通 F1-F12 键的 scancode（122, 120, 99, 118, 96, 97...）
    /// 会在 fn 模式下由硬件直接发送，不经过此路径。
    func handleKeyboardEvent(_ event: CGEvent, type: CGEventType) -> Bool {
        if Self.isInjectingSystemEvent {
            return false // 主动注入的事件直接放行
        }

        let scancode = Int(event.getIntegerValueField(.keyboardEventKeycode))

        // 如果按下了 Fn 键，我们需要判断是不是为了触发原生标准 F 键。
        // 标准 F1-F12 的 scancode 为: 122(F1), 120(F2), 99(F3), 118(F4), 96(F5),
        // 97(F6), 98(F7), 100(F8), 101(F9), 109(F10), 103(F11), 111(F12)
        // 只有当 scancode 是这些标准硬件 F 键时，我们才因为 Fn 键而放行，
        // 从而避免误杀 Keychron F4 (131) 此类带 Fn 尾巴的媒体键。
        if event.flags.contains(.maskSecondaryFn) {
            let standardFKeys = [122, 120, 99, 118, 96, 97, 98, 100, 101, 109, 103, 111]
            if standardFKeys.contains(scancode) {
                return false
            }
        }

        // 调试模式：记录所有键盘事件的 scancode
        if SettingsModel.shared.debugMode {
            log.debug("键盘事件: scancode=\(scancode) type=\(type == .keyDown ? "keyDown" : "keyUp")")
        }

        // 🔴 录制模式：通过 Notification 发送捕获数据，并吞噬按键
        if SettingsModel.shared.isRecordingKey {
            if type == .keyDown {
                DispatchQueue.main.async {
                    NotificationCenter.default.post(
                        name: NSNotification.Name("KeyRecorderCaptured"),
                        object: nil,
                        userInfo: ["type": "scan", "code": scancode]
                    )
                }
            }
            return true
        }

        // 只在 keyDown 时触发动作
        guard type == .keyDown else {
            // keyUp 也要拦截（如果是目标键），防止系统处理
            return isTargetScanCode(scancode)
        }

        let settings = SettingsModel.shared

        // 亮度降低键（scancode 模式）
        if scancode == settings.scanBrightnessDown && settings.interceptF1F2 {
            log.info("KeyboardKey: 亮度降低 (scancode=\(scancode))")
            onBrightnessDown?()
            return true
        }

        // 亮度增加键
        if Int(scancode) == settings.scanBrightnessUp && settings.interceptF1F2 {
            log.info("KeyboardKey: 亮度增加 (scancode=\(scancode))")
            onBrightnessUp?()
            return true
        }

        // Launchpad / 切换信号源键
        if scancode == settings.scanInputSwitch && settings.interceptF4 {
            log.info("KeyboardKey: 切换输入源 (scancode=\(scancode))")
            onLaunchpad?()
            return true
        }
        
        // 音量增加键
        if scancode == settings.scanVolumeUp && settings.interceptVolume {
            log.info("KeyboardKey: 音量增加 (scancode=\(scancode))")
            onVolumeUp?()
            return true
        }
        
        // 音量降低键
        if scancode == settings.scanVolumeDown && settings.interceptVolume {
            log.info("KeyboardKey: 音量降低 (scancode=\(scancode))")
            onVolumeDown?()
            return true
        }
        
        // 静音键
        if scancode == settings.scanVolumeMute && settings.interceptVolume {
            log.info("KeyboardKey: 静音切换 (scancode=\(scancode))")
            onVolumeMute?()
            return true
        }

        return false
    }

    // MARK: - 私有辅助方法

    /// 判断给定的 NX_KEYTYPE 是否为我们关心的目标按键（动态读取设置）
    private func isTargetKeyCode(_ keyCode: Int) -> Bool {
        let settings = SettingsModel.shared
        return keyCode == settings.keyBrightnessDown
            || keyCode == settings.keyBrightnessUp
            || keyCode == settings.keyInputSwitch
            || keyCode == settings.keyVolumeUp
            || keyCode == settings.keyVolumeDown
            || keyCode == settings.keyVolumeMute
    }

    /// 判断给定的键盘 scancode 是否为我们关心的目标按键
    private func isTargetScanCode(_ scancode: Int) -> Bool {
        let settings = SettingsModel.shared
        return scancode == settings.scanBrightnessDown
            || scancode == settings.scanBrightnessUp
            || scancode == settings.scanInputSwitch
            || scancode == settings.scanVolumeUp
            || scancode == settings.scanVolumeDown
            || scancode == settings.scanVolumeMute
    }

    /// 弹出辅助功能授权提示对话框
    private func showAccessibilityAlert() {
        DispatchQueue.main.async {
            let alert = NSAlert()
            alert.messageText = "需要辅助功能权限"
            alert.informativeText = """
                Lumina 需要辅助功能权限来拦截媒体按键。

                请前往：
                系统偏好设置 → 隐私与安全性 → 辅助功能
                将本应用添加到列表中并勾选启用。

                授权后请重新启动应用。
                """
            alert.alertStyle = .critical
            alert.addButton(withTitle: "打开系统偏好设置")
            alert.addButton(withTitle: "稍后再说")

            let response = alert.runModal()
            if response == .alertFirstButtonReturn {
                // 直接打开辅助功能权限面板
                let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility")!
                NSWorkspace.shared.open(url)
            }
        }
    }
}

// MARK: - C 级别回调函数（全局函数，非成员方法）

/// CGEventTap 的 C 回调函数。
///
/// ┌──────────────────────────────────────────────────────────────────────┐
/// │  为什么这是一个全局函数而不是类方法？                                  │
/// │                                                                      │
/// │  CGEventTapCreate 要求的 callback 参数类型是一个 C 函数指针            │
/// │  (@convention(c))，Swift 的实例方法和闭包都无法直接转换为 C 函数指针。  │
/// │  因此我们必须使用一个全局（或 static）函数。                           │
/// │                                                                      │
/// │  Swift 对象的恢复流程：                                               │
/// │  1. 在 start() 中，我们通过 Unmanaged.passUnretained(self).toOpaque() │
/// │     将 self 转换为 UnsafeMutableRawPointer                           │
/// │  2. 在此回调中，通过 Unmanaged<MediaKeyInterceptor>                   │
/// │     .fromOpaque(userInfo).takeUnretainedValue()                       │
/// │     将原始指针恢复为 Swift 对象                                       │
/// │  3. passUnretained / takeUnretainedValue 配对使用，不改变引用计数      │
/// │                                                                      │
/// │  陷阱警告：                                                       │
/// │  如果 MediaKeyInterceptor 在回调触发前被释放（ARC 回收），             │
/// │  此处的指针反解引用会导致 EXC_BAD_ACCESS 崩溃。                        │
/// │  因此 AppDelegate 必须强持有 MediaKeyInterceptor 的引用。              │
/// └──────────────────────────────────────────────────────────────────────┘
///
/// - Parameters:
///   - proxy: 事件代理（传递给系统，我们不直接使用）
///   - type: 事件类型（用于检测 tap 是否被系统超时禁用）
///   - event: 原始 CGEvent
///   - userInfo: 我们传入的 self 指针
/// - Returns: 返回 nil 表示吞噬事件，返回 Unmanaged.passRetained(event) 表示放行
private func mediaKeyCallback(
    proxy: CGEventTapProxy,
    type: CGEventType,
    event: CGEvent,
    userInfo: UnsafeMutableRawPointer?
) -> Unmanaged<CGEvent>? {

    // ================================================================
    //  CGEventTap 超时自动禁用恢复机制
    //
    //  当回调函数执行时间过长（系统默认超时阈值约为 500ms），
    //  macOS 会自动将 tap 禁用（type == .tapDisabledByTimeout）。
    //  这通常发生在 I2C 通信延迟或线程阻塞时。
    //  检测到此情况后，我们必须立即重新启用 tap。
    // ================================================================
    if type == .tapDisabledByTimeout || type == .tapDisabledByUserInput {
        if let userInfo = userInfo {
            let interceptor = Unmanaged<MediaKeyInterceptor>.fromOpaque(userInfo).takeUnretainedValue()
            interceptor.log.warning("CGEventTap 被系统超时禁用，正在重新启用...")
            // 找到原始的 mach port 并重新启用
            if let tap = interceptor.eventTap {
                CGEvent.tapEnable(tap: tap, enable: true)
                interceptor.log.info("CGEventTap 已重新启用。")
            }
        }
        return Unmanaged.passRetained(event)
    }

    // 安全恢复 self 指针
    guard let userInfo = userInfo else {
        return Unmanaged.passRetained(event)
    }

    // ================================================================
    //  Unmanaged 指针恢复详解：
    //
    //  Unmanaged<T>.fromOpaque(_:) 将原始指针（void*）重新解释为
    //  指向 T 类型对象的非托管引用。
    //
    //  takeUnretainedValue() 从非托管引用中提取 Swift 对象，
    //  且不增加引用计数（与 start() 中的 passUnretained 对应）。
    //
    //  如果改用 takeRetainedValue()，每次回调都会增加引用计数，
    //  导致对象永远无法被 ARC 回收（内存泄漏）。
    // ================================================================
    let interceptor = Unmanaged<MediaKeyInterceptor>.fromOpaque(userInfo).takeUnretainedValue()

    // 根据事件类型分发到不同处理器
    if type == .keyDown || type == .keyUp {
        // 标准键盘事件 → 处理 Keychron 等第三方键盘的功能键
        let shouldConsume = interceptor.handleKeyboardEvent(event, type: type)
        return shouldConsume ? nil : Unmanaged.passRetained(event)
    } else {
        // NX_SYSDEFINED 事件 → 处理 Apple 原生媒体键
        let shouldConsume = interceptor.handleMediaKeyEvent(event)
        return shouldConsume ? nil : Unmanaged.passRetained(event)
    }
}

// MARK: - ShanghaiLogger 扩展（warning 级别）
extension ShanghaiLogger {

    /// 警告级别日志
    func warning(_ message: String) {
        print("[\(currentTimestamp())] [WARN] \(message)")
    }
}

// MARK: - 物理微动监听层 (双轨架构)
// 引入 IOHIDManager 补充鉴权，对抗由于硬件/驱动怪癖导致的 Keychron Delete 伪装成媒体键问题。

import IOKit.hid

class PhysicalKeyMonitor {
    static let shared = PhysicalKeyMonitor()
    
    private var hidManager: IOHIDManager?
    fileprivate let log = ShanghaiLogger.shared
    
    // 每次发生物理按键按下时，记录其 Usage Page 和 Usage ID，以及发生的时间戳
    private var lastPhysicalEventTime: Date = Date.distantPast
    private var lastPhysicalUsagePage: Int = 0
    private var lastPhysicalUsage: Int = 0
    
    // 保护队列以确保多线程安全
    private let queue = DispatchQueue(label: "com.displaytoolbox.physicalkeymonitor")
    
    private init() {}
    
    func start() {
        // 创建 IOHIDManager
        hidManager = IOHIDManagerCreate(kCFAllocatorDefault, IOOptionBits(kIOHIDOptionsTypeNone))
        guard let manager = hidManager else {
            log.error("无法创建 IOHIDManager")
            return
        }
        
        // 匹配多种设备/页面：
        // 0x01 / 0x06: Generic Desktop - Keyboard
        let keyboardDict1 = createMatchingDictionary(page: kHIDPage_GenericDesktop, usage: kHIDUsage_GD_Keyboard)
        let keyboardDict2 = createMatchingDictionary(page: kHIDPage_GenericDesktop, usage: kHIDUsage_GD_Keypad)
        // 0x0C: Consumer Control (音量/亮度键等所在的 Page)
        let consumerDict = createMatchingDictionary(page: kHIDPage_Consumer, usage: 0)
        
        let matchArray = [keyboardDict1, keyboardDict2, consumerDict] as CFArray
        IOHIDManagerSetDeviceMatchingMultiple(manager, matchArray)
        
        let context = Unmanaged.passUnretained(self).toOpaque()
        
        // 注册回调监听所有 Input Value 变化
        IOHIDManagerRegisterInputValueCallback(manager, hidInputValueCallback, context)
        
        // 绑定到主循环
        IOHIDManagerScheduleWithRunLoop(manager, CFRunLoopGetMain(), CFRunLoopMode.commonModes.rawValue)
        
        // 开启监听
        let result = IOHIDManagerOpen(manager, IOOptionBits(kIOHIDOptionsTypeNone))
        if result == kIOReturnSuccess {
            log.info("PhysicalKeyMonitor started")
        } else {
            log.error("PhysicalKeyMonitor failed to start: 返回码 \(result)")
        }
    }
    
    /// 当系统上层收到一个 `NX_SYSDEFINED` 的可疑行为时（比如判定为调暗亮度）
    /// 调用此函数，向下核对刚刚 200ms 发生的物理按键究竟是什么。
    /// - Returns: false 表示这可能是假媒体键（比如物理按下的是 Delete）；true 表示放行（可能是真媒体键、虚拟键盘或判断超时）
    func isRecentMediaKey() -> Bool {
        return queue.sync {
            let now = Date()
            let diff = now.timeIntervalSince(lastPhysicalEventTime)
            
            // 如果最近 200ms 内发生了微动
            if diff < 0.2 {
                // Delete 键在 Keyboard Page (0x07) 的 Usage 为:
                // 0x4C (76) -> Forward Delete (fn + backspace, 也就是大键盘的 Del)
                // 0x2A (42) -> Backspace (退格键)
                // 特殊键盘的奇怪映射可能也包含在这里
                if lastPhysicalUsagePage == 0x07 {
                    if lastPhysicalUsage == 76 || lastPhysicalUsage == 42 {
                        log.info("Blocked fake media key derived from Delete key (Usage:\(lastPhysicalUsage))，阻断放行！")
                        return false
                    }
                }
            }
            
            // 信任该事件 (真实的 Consumer 微动 / 超过 200ms 外的遗留信号 / 找不到物理来源虚拟键盘)
            return true
        }
    }
    
    // MARK: - 辅助/私有
    
    private func createMatchingDictionary(page: Int, usage: Int) -> CFDictionary {
        var dict: [String: Any] = [
            kIOHIDDeviceUsagePageKey as String: page
        ]
        if usage != 0 {
            dict[kIOHIDDeviceUsageKey as String] = usage
        }
        return dict as CFDictionary
    }
    
    fileprivate func handleInputValue(value: IOHIDValue) {
        let element = IOHIDValueGetElement(value)
        let usagePage = Int(IOHIDElementGetUsagePage(element))
        let usage = Int(IOHIDElementGetUsage(element))
        let intValue = IOHIDValueGetIntegerValue(value)
        
        // 我们只在按键按下时记录状态 (通常 1 或更高，大部分为 1)
        if intValue == 1 {
            queue.async {
                self.lastPhysicalEventTime = Date()
                self.lastPhysicalUsagePage = usagePage
                self.lastPhysicalUsage = usage
                
                if SettingsModel.shared.debugMode {
                    self.log.debug("📡 HID 物理微动: Page=0x\(String(usagePage, radix: 16)) Usage=\(usage)")
                }
            }
        }
    }
}

// C 回调函数必须放在顶层作用域
private func hidInputValueCallback(context: UnsafeMutableRawPointer?, result: IOReturn, sender: UnsafeMutableRawPointer?, value: IOHIDValue) {
    guard let context = context else { return }
    let monitor = Unmanaged<PhysicalKeyMonitor>.fromOpaque(context).takeUnretainedValue()
    monitor.handleInputValue(value: value)
}
