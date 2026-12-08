//
//  AppDelegate.swift
//  DisplayToolbox
//
//  核心职责：应用程序生命周期管理、状态栏（Menu Bar）UI 挂载、
//  NSPopover 弹出面板管理、底层事件拦截器的初始化与销毁。
//
//  交互设计：
//  - 左键单击状态栏图标 → 弹出/关闭精美的 SwiftUI 控制面板
//  - 右键单击状态栏图标 → 弹出简洁的上下文菜单（快捷操作 + 退出）
//

import Cocoa
import SwiftUI

// MARK: - 应用入口

/// 使用传统 NSApplication 启动流程，而非 SwiftUI 的 @main。
/// 原因：CGEventTap 必须在 AppKit 事件循环中运行，SwiftUI 生命周期无法提供
/// 足够底层的 RunLoop 控制权。
class AppDelegate: NSObject, NSApplicationDelegate {

    // MARK: - 属性

    /// 状态栏图标实例，持有引用防止被 ARC 回收
    private var statusItem: NSStatusItem!

    /// 弹出面板（NSPopover，承载 SwiftUI 视图）
    private var popover: NSPopover!

    /// 右键上下文菜单
    private var contextMenu: NSMenu!

    /// 事件监听器（用于点击 Popover 外部时自动关闭）
    private var eventMonitor: Any?

    /// 底层媒体键拦截器（CGEventTap 核心引擎）
    private let mediaKeyInterceptor = MediaKeyInterceptor()

    /// 亮度控制器（防抖 + m1ddc 调用）
    private let brightnessController = BrightnessController()
    
    /// 音量控制器（Toolbox 功能扩展）
    private let volumeController = VolumeController()
    
    /// 系统硬件直接控制器 (应对无外接音箱情况，或同步调节需求)
    private let systemHardwareController = SystemHardwareController()

    /// 输入源切换控制器
    private let inputSourceController = InputSourceController()

    /// SwiftUI 视图模型（桥接底层控制器与 UI 层）
    private let viewModel = DisplayViewModel()

    /// BetterDisplay 风格亮度浮动 HUD
    private let brightnessHud = BrightnessHudWindow()

    /// 设置窗口控制器
    private let settingsWindowController = SettingsWindowController()

    /// 上海时区日志器
    private let log = ShanghaiLogger.shared

    // MARK: - 生命周期

    func applicationDidFinishLaunching(_ notification: Notification) {
        log.info("Lumina 启动完成，准备挂载底层拦截器...")

        // 1. 将底层控制器注入 ViewModel
        viewModel.brightnessController = brightnessController
        viewModel.volumeController = volumeController
        viewModel.systemHardwareController = systemHardwareController
        viewModel.inputSourceController = inputSourceController

        // 2. 从硬件读取所有已连接显示器的初始状态（亮度、音量）
        initializeHardwareStatus()

        // 3. 构建状态栏 UI
        setupStatusBar()

        // 4. 构建 Popover 弹出面板
        setupPopover()

        // 5. 构建右键上下文菜单
        setupContextMenu()

        // 6. 绑定媒体键回调
        bindMediaKeyActions()

        // 7. 启动底层双轨监听机制 (Physical HID + CGEventTap)
        PhysicalKeyMonitor.shared.start()
        mediaKeyInterceptor.start()
        viewModel.isInterceptorActive = true
        
        // 8. 挂载 Cary Audio 长连接
        if SettingsModel.shared.volumeControlTarget == 3 {
            CaryAudioController.shared.connect(ip: SettingsModel.shared.caryAudioIP)
        }

        // 8.5 启动 CoreAudio 音频输出设备实时监测与自动切换
        AudioOutputManager.shared.onTargetAutoSwitched = { [weak self] _, _ in
            DispatchQueue.main.async {
                self?.viewModel.refreshDisplays()
            }
        }
        AudioOutputManager.shared.startMonitoring()

        // 9. 启动硬件状态定时轮询系统
        startHardwarePolling()

        log.info("所有子系统初始化完毕，Lumina 进入待命状态。")
    }

    func applicationWillTerminate(_ notification: Notification) {
        log.info("Lumina 正在关闭，释放 CGEventTap 资源...")
        mediaKeyInterceptor.stop()
        AudioOutputManager.shared.stopMonitoring()
        removeEventMonitor()
    }

    // MARK: - 硬件亮度初始化
    /// 在应用启动时，从硬件读取所有已连接显示器的当前亮度与音量值。
    private func initializeHardwareStatus() {
        let screens = NSScreen.screens
        log.info("正在从硬件读取 \(screens.count) 个显示器的状态...")

        for (index, _) in screens.enumerated() {
            let displayId = index + 1
            let brightness = brightnessController.initializeDisplay(displayId: displayId)
            let volume = volumeController.initializeDisplay(displayId: displayId)
            log.info("显示器 \(displayId) 初始化完成 - 亮度: \(brightness)%, 音量: \(volume)%")
        }

        // 刷新 ViewModel 使 UI 同步
        viewModel.refreshDisplays()
        log.info("硬件状态初始化完成。")
    }

    private var hardwarePollTimer: Timer?

    private func startHardwarePolling() {
        hardwarePollTimer?.invalidate()
        // 每 15 秒非阻塞拉取硬件真实参数
        hardwarePollTimer = Timer.scheduledTimer(withTimeInterval: 15.0, repeats: true) { [weak self] _ in
            guard let self = self else { return }
            
            // TCP 瞬时直接轮询（如果是网络播放器目标）
            if SettingsModel.shared.volumeControlTarget == 3 {
                CaryAudioController.shared.syncStatus()
            }
            
            // DDC 慢速总线轮询放入后台，避免界面卡死
            DispatchQueue.global(qos: .background).async {
                // self.log.info("定时轮询: 正在从底层硬件抓取最新亮度和音量...")
                let screens = NSScreen.screens
                for (index, _) in screens.enumerated() {
                    let displayId = index + 1
                    _ = self.brightnessController.initializeDisplay(displayId: displayId)
                    _ = self.volumeController.initializeDisplay(displayId: displayId)
                }
                
                // 刷新 UI
                DispatchQueue.main.async {
                    self.viewModel.refreshDisplays()
                }
            }
        }
    }

    // MARK: - 状态栏 UI 构建

    /// 在 macOS 状态栏创建一个常驻图标。
    /// 左键点击 → 弹出 Popover 面板
    /// 右键点击 → 弹出上下文菜单
    private func setupStatusBar() {
        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)

        if let button = statusItem.button {
            button.image = NSImage(
                systemSymbolName: "display",
                accessibilityDescription: "Lumina"
            )
            button.image?.size = NSSize(width: 18, height: 18)
            button.image?.isTemplate = true

            // 使用 sendAction 拦截按钮点击（左键/右键分发）
            button.action = #selector(statusBarButtonClicked(_:))
            button.target = self
            button.sendAction(on: [.leftMouseUp, .rightMouseUp])
        }

        log.info("状态栏图标已创建，支持左键（Popover）/ 右键（菜单）交互。")
    }

    // MARK: - Popover 面板构建

    /// 创建 NSPopover 并嵌入 SwiftUI 视图。
    /// 外观风格：强制深色毛玻璃背景，确保在任何系统外观和壁纸下都可读。
    ///
    /// 关键：必须强制设置 darkAqua 外观！
    /// NSVisualEffectView 的材质会根据系统外观和壁纸颜色自适应，
    /// 如果系统处于浅色模式或壁纸偏亮，hudWindow 材质会变成半透明浅色，
    /// 导致白色文字完全不可见。通过强制 darkAqua，确保面板始终是深色风格。
    private func setupPopover() {
        popover = NSPopover()
        popover.contentSize = NSSize(width: 320, height: 420)
        popover.behavior = .transient
        popover.animates = true

        let contentView = PopoverContentView(
            viewModel: viewModel,
            onOpenSettings: { [weak self] in
                self?.closePopover()
                self?.settingsWindowController.showWindow()
            }
        )

        let hostingController = NSHostingController(rootView: contentView)
        hostingController.view.appearance = NSAppearance(named: .darkAqua)

        popover.contentViewController = hostingController

        log.info("NSPopover 已创建，SwiftUI 视图已嵌入。")
    }

    // MARK: - 右键上下文菜单构建

    /// 创建一个简洁的右键菜单，提供快捷操作入口。
    private func setupContextMenu() {
        contextMenu = NSMenu()

        // 设置
        let settingsItem = NSMenuItem(
            title: "设置...",
            action: #selector(openSettings),
            keyEquivalent: ","
        )
        settingsItem.target = self
        contextMenu.addItem(settingsItem)

        contextMenu.addItem(NSMenuItem.separator())

        // 退出
        let quitItem = NSMenuItem(
            title: "退出 Lumina",
            action: #selector(quitApp),
            keyEquivalent: "q"
        )
        quitItem.target = self
        contextMenu.addItem(quitItem)

        log.info("右键上下文菜单已构建。")
    }

    // MARK: - 状态栏点击事件分发

    /// 处理状态栏按钮的鼠标点击事件。
    /// 根据鼠标按键类型分发到不同的 UI 响应流程。
    @objc private func statusBarButtonClicked(_ sender: NSStatusBarButton) {
        let event = NSApp.currentEvent!

        if event.type == .rightMouseUp {
            // 右键 → 弹出上下文菜单
            log.info("状态栏右键点击 → 弹出上下文菜单")
            closePopover()
            statusItem.menu = contextMenu
            statusItem.button?.performClick(nil)
            // 延迟清除菜单引用，恢复按钮的自定义 action 行为
            DispatchQueue.main.async {
                self.statusItem.menu = nil
            }
        } else {
            // 左键 → 切换 Popover
            log.info("状态栏左键点击 → 切换 Popover")
            togglePopover()
        }
    }

    // MARK: - Popover 控制

    /// 切换 Popover 的显示/隐藏状态
    private func togglePopover() {
        if popover.isShown {
            closePopover()
        } else {
            showPopover()
        }
    }

    /// 打开 Popover 面板
    private func showPopover() {
        guard let button = statusItem.button else { return }

        // 刷新显示器信息
        viewModel.refreshDisplays()

        // 从状态栏按钮下方弹出
        popover.show(relativeTo: button.bounds, of: button, preferredEdge: .minY)

        // 关键：弹出后强制将 Popover 底层窗口设置为深色外观，确保尖角与主体材质完全一致
        if let popoverWindow = popover.contentViewController?.view.window {
            popoverWindow.appearance = NSAppearance(named: .darkAqua)
            popoverWindow.isOpaque = false
            popoverWindow.backgroundColor = .clear
        }

        // 安装全局事件监听器：点击 Popover 外部区域时自动关闭
        installEventMonitor()

        log.info("Popover 已显示。")
    }

    /// 关闭 Popover 面板
    private func closePopover() {
        popover.performClose(nil)
        removeEventMonitor()
        log.info("Popover 已关闭。")
    }

    // MARK: - 全局事件监听器（Popover 外部点击关闭）

    /// 安装一个全局事件监听器，当用户点击 Popover 外部时自动关闭面板。
    /// 这是 macOS Menu Bar App 的标准交互模式。
    private func installEventMonitor() {
        eventMonitor = NSEvent.addGlobalMonitorForEvents(
            matching: [.leftMouseDown, .rightMouseDown]
        ) { [weak self] _ in
            self?.closePopover()
        }
    }

    /// 移除全局事件监听器
    private func removeEventMonitor() {
        if let monitor = eventMonitor {
            NSEvent.removeMonitor(monitor)
            eventMonitor = nil
        }
    }

    // MARK: - 媒体键信号路由绑定

    /// 将 MediaKeyInterceptor 捕获到的物理按键信号绑定到对应的硬件控制动作。
    /// 每次按键触发时，ScreenLocator 会实时感知鼠标所在的物理屏幕，
    /// 将操作精准打击到正确的显示器上。
    private func bindMediaKeyActions() {
        mediaKeyInterceptor.onBrightnessDown = { [weak self] in
            guard let self = self else { return }
            let screenInfo = ScreenLocator.currentScreenInfo()
            let displayId = screenInfo.index
            let target = SettingsModel.shared.brightnessControlTarget
            let syncAll = SettingsModel.shared.syncAllDisplaysBrightness
            self.log.info("F1 拦截 -> 降低亮度 | 当前屏幕: \(screenInfo.localizedName) (isBuiltin: \(screenInfo.isBuiltin)) | 目标设定: \(target) | 双屏同步: \(syncAll)")
            
            if syncAll {
                self.brightnessController.decreaseBrightness(displayId: displayId)
                let newBrightness = self.brightnessController.currentBrightness(for: displayId)
                let screenCount = NSScreen.screens.count
                for otherId in 1...max(1, screenCount) where otherId != displayId {
                    self.brightnessController.setBrightness(displayId: otherId, brightness: newBrightness)
                }
                DispatchQueue.main.async {
                    self.viewModel.refreshDisplays()
                    self.brightnessHud.show(value: newBrightness, screenIndex: displayId, type: .brightness)
                }
                return
            }

            if screenInfo.isBuiltin {
                self.brightnessController.decreaseBrightness(displayId: displayId)
                let newBrightness = self.brightnessController.currentBrightness(for: displayId)
                DispatchQueue.main.async {
                    self.viewModel.refreshDisplays()
                    self.brightnessHud.show(value: newBrightness, screenIndex: displayId, type: .brightness)
                }
            } else {
                if target == 0 || target == 2 {
                    self.brightnessController.decreaseBrightness(displayId: displayId)
                    let newBrightness = self.brightnessController.currentBrightness(for: displayId)
                    DispatchQueue.main.async {
                        self.viewModel.refreshDisplays()
                        self.brightnessHud.show(value: newBrightness, screenIndex: displayId, type: .brightness)
                    }
                }
                if target == 1 || target == 2 {
                    self.systemHardwareController.decreaseBrightness()
                }
            }
        }

        mediaKeyInterceptor.onBrightnessUp = { [weak self] in
            guard let self = self else { return }
            let screenInfo = ScreenLocator.currentScreenInfo()
            let displayId = screenInfo.index
            let target = SettingsModel.shared.brightnessControlTarget
            let syncAll = SettingsModel.shared.syncAllDisplaysBrightness
            self.log.info("F2 拦截 -> 增加亮度 | 当前屏幕: \(screenInfo.localizedName) (isBuiltin: \(screenInfo.isBuiltin)) | 目标设定: \(target) | 双屏同步: \(syncAll)")
            
            if syncAll {
                self.brightnessController.increaseBrightness(displayId: displayId)
                let newBrightness = self.brightnessController.currentBrightness(for: displayId)
                let screenCount = NSScreen.screens.count
                for otherId in 1...max(1, screenCount) where otherId != displayId {
                    self.brightnessController.setBrightness(displayId: otherId, brightness: newBrightness)
                }
                DispatchQueue.main.async {
                    self.viewModel.refreshDisplays()
                    self.brightnessHud.show(value: newBrightness, screenIndex: displayId, type: .brightness)
                }
                return
            }

            if screenInfo.isBuiltin {
                self.brightnessController.increaseBrightness(displayId: displayId)
                let newBrightness = self.brightnessController.currentBrightness(for: displayId)
                DispatchQueue.main.async {
                    self.viewModel.refreshDisplays()
                    self.brightnessHud.show(value: newBrightness, screenIndex: displayId, type: .brightness)
                }
            } else {
                if target == 0 || target == 2 {
                    self.brightnessController.increaseBrightness(displayId: displayId)
                    let newBrightness = self.brightnessController.currentBrightness(for: displayId)
                    DispatchQueue.main.async {
                        self.viewModel.refreshDisplays()
                        self.brightnessHud.show(value: newBrightness, screenIndex: displayId, type: .brightness)
                    }
                }
                if target == 1 || target == 2 {
                    self.systemHardwareController.increaseBrightness()
                }
            }
        }

        mediaKeyInterceptor.onLaunchpad = { [weak self] in
            guard let self = self else { return }
            let displayId = ScreenLocator.currentDisplayIndex()
            let syncAll = SettingsModel.shared.syncAllDisplaysBrightness
            self.log.info("F4 拦截 -> 切换输入源 | 目标显示器索引: \(displayId) | 双屏同步: \(syncAll)")
            if syncAll {
                self.inputSourceController.switchInputAll(baseDisplayId: displayId)
            } else {
                self.inputSourceController.switchInput(displayId: displayId)
            }
        }
        
        mediaKeyInterceptor.onVolumeDown = { [weak self] in
            guard let self = self else { return }
            let screenInfo = ScreenLocator.currentScreenInfo()
            let displayId = screenInfo.index
            let target = SettingsModel.shared.volumeControlTarget
            
            if screenInfo.isBuiltin {
                if target == 3 {
                    CaryAudioController.shared.decreaseVolume(step: SettingsModel.shared.volumeStep) { [weak self] newVol in
                        DispatchQueue.main.async {
                            let pct = newVol >= 0 ? newVol : CaryAudioController.shared.currentVolumePercentage
                            self?.viewModel.targetAudioVolume = pct
                            self?.brightnessHud.show(value: pct, screenIndex: displayId, type: .volume)
                        }
                    }
                } else {
                    self.systemHardwareController.decreaseVolume { [weak self] newVol in
                        DispatchQueue.main.async {
                            self?.viewModel.targetAudioVolume = newVol
                            self?.viewModel.refreshDisplays()
                            self?.brightnessHud.show(value: newVol, screenIndex: displayId, type: .volume)
                        }
                    }
                }
                return
            }

            if target == 0 || target == 2 {
                self.volumeController.decreaseVolume(displayId: displayId)
                let newVol = self.volumeController.currentVolume(for: displayId)
                DispatchQueue.main.async {
                    self.viewModel.targetAudioVolume = newVol
                    self.viewModel.refreshDisplays()
                    self.brightnessHud.show(value: newVol, screenIndex: displayId, type: .volume)
                }
            }
            if target == 1 || target == 2 {
                self.systemHardwareController.decreaseVolume { [weak self] newVol in
                    DispatchQueue.main.async {
                        self?.viewModel.targetAudioVolume = newVol
                        self?.viewModel.refreshDisplays()
                        self?.brightnessHud.show(value: newVol, screenIndex: displayId, type: .volume)
                    }
                }
            }
            if target == 3 {
                CaryAudioController.shared.decreaseVolume(step: SettingsModel.shared.volumeStep) { [weak self] newVol in
                    DispatchQueue.main.async {
                        let pct = newVol >= 0 ? newVol : CaryAudioController.shared.currentVolumePercentage
                        self?.viewModel.targetAudioVolume = pct
                        self?.brightnessHud.show(value: pct, screenIndex: displayId, type: .volume)
                    }
                }
            }
        }

        mediaKeyInterceptor.onVolumeUp = { [weak self] in
            guard let self = self else { return }
            let screenInfo = ScreenLocator.currentScreenInfo()
            let displayId = screenInfo.index
            let target = SettingsModel.shared.volumeControlTarget
            
            if screenInfo.isBuiltin {
                if target == 3 {
                    CaryAudioController.shared.increaseVolume(step: SettingsModel.shared.volumeStep) { [weak self] newVol in
                        DispatchQueue.main.async {
                            let pct = newVol >= 0 ? newVol : CaryAudioController.shared.currentVolumePercentage
                            self?.viewModel.targetAudioVolume = pct
                            self?.brightnessHud.show(value: pct, screenIndex: displayId, type: .volume)
                        }
                    }
                } else {
                    self.systemHardwareController.increaseVolume { [weak self] newVol in
                        DispatchQueue.main.async {
                            self?.viewModel.targetAudioVolume = newVol
                            self?.viewModel.refreshDisplays()
                            self?.brightnessHud.show(value: newVol, screenIndex: displayId, type: .volume)
                        }
                    }
                }
                return
            }

            if target == 0 || target == 2 {
                self.volumeController.increaseVolume(displayId: displayId)
                let newVol = self.volumeController.currentVolume(for: displayId)
                DispatchQueue.main.async {
                    self.viewModel.targetAudioVolume = newVol
                    self.viewModel.refreshDisplays()
                    self.brightnessHud.show(value: newVol, screenIndex: displayId, type: .volume)
                }
            }
            if target == 1 || target == 2 {
                self.systemHardwareController.increaseVolume { [weak self] newVol in
                    DispatchQueue.main.async {
                        self?.viewModel.targetAudioVolume = newVol
                        self?.viewModel.refreshDisplays()
                        self?.brightnessHud.show(value: newVol, screenIndex: displayId, type: .volume)
                    }
                }
            }
            if target == 3 {
                CaryAudioController.shared.increaseVolume(step: SettingsModel.shared.volumeStep) { [weak self] newVol in
                    DispatchQueue.main.async {
                        let pct = newVol >= 0 ? newVol : CaryAudioController.shared.currentVolumePercentage
                        self?.viewModel.targetAudioVolume = pct
                        self?.brightnessHud.show(value: pct, screenIndex: displayId, type: .volume)
                    }
                }
            }
        }
        
        mediaKeyInterceptor.onVolumeMute = { [weak self] in
            guard let self = self else { return }
            let screenInfo = ScreenLocator.currentScreenInfo()
            let displayId = screenInfo.index
            let target = SettingsModel.shared.volumeControlTarget
            self.log.info("静音键拦截 -> 目标控制设定: \(target), 屏幕: \(screenInfo.localizedName) (isBuiltin: \(screenInfo.isBuiltin))")
            
            if screenInfo.isBuiltin {
                if target == 3 {
                    CaryAudioController.shared.toggleMute { [weak self] newVol in
                        DispatchQueue.main.async {
                            let pct = newVol >= 0 ? newVol : CaryAudioController.shared.currentVolumePercentage
                            self?.viewModel.targetAudioVolume = pct
                            self?.brightnessHud.show(value: pct, screenIndex: displayId, type: .volume)
                        }
                    }
                } else {
                    self.systemHardwareController.toggleMute { [weak self] newVol in
                        DispatchQueue.main.async {
                            self?.viewModel.targetAudioVolume = newVol
                            self?.viewModel.refreshDisplays()
                            self?.brightnessHud.show(value: newVol, screenIndex: displayId, type: .volume)
                        }
                    }
                }
                return
            }

            if target == 0 {
                let newVol = self.volumeController.toggleMute(displayId: displayId)
                DispatchQueue.main.async {
                    self.viewModel.targetAudioVolume = newVol
                    self.viewModel.refreshDisplays()
                    self.brightnessHud.show(value: newVol, screenIndex: displayId, type: .volume)
                }
            } else if target == 1 {
                self.systemHardwareController.toggleMute { [weak self] newVol in
                    DispatchQueue.main.async {
                        self?.viewModel.targetAudioVolume = newVol
                        self?.viewModel.refreshDisplays()
                        self?.brightnessHud.show(value: newVol, screenIndex: displayId, type: .volume)
                    }
                }
            } else if target == 2 {
                let newVol = self.volumeController.toggleMute(displayId: displayId)
                self.systemHardwareController.toggleMute { [weak self] _ in
                    DispatchQueue.main.async {
                        self?.viewModel.targetAudioVolume = newVol
                        self?.viewModel.refreshDisplays()
                        self?.brightnessHud.show(value: newVol, screenIndex: displayId, type: .volume)
                    }
                }
            } else if target == 3 {
                CaryAudioController.shared.toggleMute { [weak self] newVol in
                    DispatchQueue.main.async {
                        let pct = newVol >= 0 ? newVol : CaryAudioController.shared.currentVolumePercentage
                        self?.viewModel.targetAudioVolume = pct
                        self?.brightnessHud.show(value: pct, screenIndex: displayId, type: .volume)
                    }
                }
            }
        }

        log.info("媒体键信号路由绑定完成。")
    }

    // MARK: - 菜单动作

    @objc private func openSettings() {
        settingsWindowController.showWindow()
    }

    @objc private func quitApp() {
        log.info("用户手动触发退出。")
        NSApplication.shared.terminate(nil)
    }
}

// MARK: - 系统硬件操作直接控制器
// 应对无外接音箱的情况，或者内外同步调控

class SystemHardwareController {
    
    // MARK: - 音量控制 (通过 AppleScript 静默执行以避免原生HUD)
    // 采用静默执行并返回新音量，配合工具箱自己的自定义 HUD 弹窗。
    
    func increaseVolume(completion: @escaping (Int) -> Void) {
        let step = SettingsModel.shared.volumeStep
        let script = """
        set currentVolume to output volume of (get volume settings)
        set remainder to currentVolume mod \(step)
        if remainder > (\(step) / 2) then
            set baseVolume to currentVolume + (\(step) - remainder)
        else
            set baseVolume to currentVolume - remainder
        end if
        set newVolume to baseVolume + \(step)
        if newVolume > 100 then set newVolume to 100
        set volume output volume newVolume
        return newVolume
        """
        runAppleScript(script) { result in
            completion(result ?? 50)
        }
    }
    
    func decreaseVolume(completion: @escaping (Int) -> Void) {
        let step = SettingsModel.shared.volumeStep
        let script = """
        set currentVolume to output volume of (get volume settings)
        set remainder to currentVolume mod \(step)
        if remainder > (\(step) / 2) then
            set baseVolume to currentVolume + (\(step) - remainder)
        else
            set baseVolume to currentVolume - remainder
        end if
        set newVolume to baseVolume - \(step)
        if newVolume < 0 then set newVolume to 0
        set volume output volume newVolume
        return newVolume
        """
        runAppleScript(script) { result in
            completion(result ?? 50)
        }
    }
    
    func toggleMute(completion: @escaping (Int) -> Void) {
        let script = """
        set isMuted to output muted of (get volume settings)
        set volume output muted not isMuted
        if not isMuted then
            return 0
        else
            return output volume of (get volume settings)
        end if
        """
        runAppleScript(script) { result in
            completion(result ?? 50)
        }
    }

    func setVolume(_ volume: Int, completion: ((Int) -> Void)? = nil) {
        let clamped = max(0, min(100, volume))
        let script = """
        set volume output volume \(clamped)
        return \(clamped)
        """
        runAppleScript(script) { result in
            completion?(result ?? clamped)
        }
    }

    func getVolume(completion: @escaping (Int) -> Void) {
        let script = "return output volume of (get volume settings)"
        runAppleScript(script) { result in
            completion(result ?? 50)
        }
    }
    
    private func runAppleScript(_ script: String, completion: @escaping (Int?) -> Void) {
        DispatchQueue.global(qos: .userInitiated).async {
            var error: NSDictionary?
            if let appleScript = NSAppleScript(source: script) {
                let descriptor = appleScript.executeAndReturnError(&error)
                if let err = error {
                    ShanghaiLogger.shared.error("AppleScript 音量控制执行失败: \(err)")
                    completion(nil)
                } else {
                    completion(Int(descriptor.int32Value))
                }
            } else {
                completion(nil)
            }
        }
    }
    
    // MARK: - 亮度控制 (通过系统事件注入显示原生 HUD)
    
    func increaseBrightness() {
        injectMediaKeyEvent(keyType: NxKeyType.brightnessUp)
    }
    
    func decreaseBrightness() {
        injectMediaKeyEvent(keyType: NxKeyType.brightnessDown)
    }
    
    /// 发送一个系统级的媒体按键事件，用于唤醒系统的原生行为。
    private func injectMediaKeyEvent(keyType: Int) {
        // 设置注入标记，防止我们的拦截器自己捕获自己（死循环）
        MediaKeyInterceptor.isInjectingSystemEvent = true
        
        let loc = NSPoint.zero
        
        // 构造 KeyDown 事件
        if let eventDown = NSEvent.otherEvent(
            with: .systemDefined,
            location: loc,
            modifierFlags: NSEvent.ModifierFlags(rawValue: 0xA00),
            timestamp: 0,
            windowNumber: 0,
            context: nil,
            subtype: 8,
            data1: Int((keyType << 16) | (0xA << 8)),
            data2: -1
        ) {
            eventDown.cgEvent?.post(tap: .cghidEventTap)
        }
        
        // 构造 KeyUp 事件 (必须有)
        if let eventUp = NSEvent.otherEvent(
            with: .systemDefined,
            location: loc,
            modifierFlags: NSEvent.ModifierFlags(rawValue: 0xB00),
            timestamp: 0,
            windowNumber: 0,
            context: nil,
            subtype: 8,
            data1: Int((keyType << 16) | (0xB << 8)),
            data2: -1
        ) {
            eventUp.cgEvent?.post(tap: .cghidEventTap)
        }
        
        // 使用 DispatchQueue 延迟解除标记，确保系统已经在事件队列里处理过了。
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.1) {
            MediaKeyInterceptor.isInjectingSystemEvent = false
        }
    }
    
    /// NxKeyType 局部重新定义
    private struct NxKeyType {
        static let soundUp: Int = 0
        static let soundDown: Int = 1
        static let brightnessUp: Int = 2
        static let brightnessDown: Int = 3
        static let mute: Int = 7
    }
}

