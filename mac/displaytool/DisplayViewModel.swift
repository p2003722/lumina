//
//  DisplayViewModel.swift
//  DisplayToolbox
//
//  核心职责：作为 SwiftUI 界面与底层硬件控制器之间的桥梁层。
//  实现 ObservableObject 协议，将 BrightnessController 和 InputSourceController
//  的状态通过 @Published 属性暴露给 SwiftUI 视图层，实现数据驱动的 UI 更新。
//

import SwiftUI
import Combine

/// 单个显示器的状态模型
struct DisplayInfo: Identifiable {

    let id: Int

    /// 显示器名称（例如："显示器 1 [主屏幕]"）
    var name: String

    /// 分辨率描述
    var resolution: String

    /// 当前亮度 (0-100)
    var brightness: Int

    /// 当前音量 (0-100)
    var volume: Int

    /// 当前输入源名称
    var currentInputName: String

    /// 是否为主屏幕
    var isMain: Bool
}

class DisplayViewModel: ObservableObject {

    // MARK: - 发布属性（驱动 SwiftUI 视图更新）

    /// 所有已连接的显示器信息
    @Published var displays: [DisplayInfo] = []

    /// 当前选中操作的显示器索引（1-based）
    @Published var activeDisplayId: Int = 1

    /// 事件拦截器运行状态
    @Published var isInterceptorActive: Bool = false

    /// 最近一次操作的日志消息
    @Published var lastActionLog: String = "等待操作..."

    // MARK: - 底层控制器引用

    /// 亮度控制器（由 AppDelegate 注入）
    var brightnessController: BrightnessController?

    /// 音量控制器（由 AppDelegate 注入）
    var volumeController: VolumeController?

    /// 系统硬件控制器（由 AppDelegate 注入）
    var systemHardwareController: SystemHardwareController?

    /// 输入源切换控制器（由 AppDelegate 注入）
    var inputSourceController: InputSourceController?

    /// 当前激活的音频设备音量（用于 UI 展示与拖拽）
    @Published var targetAudioVolume: Int = 50

    /// 当前音频目标的描述名称
    var audioTargetName: String {
        switch SettingsModel.shared.volumeControlTarget {
        case 1:
            return "系统硬件"
        case 2:
            return "双屏联动"
        case 3:
            return "Cary Audio"
        default:
            return "外接显示器"
        }
    }

    /// 上海时区日志器
    private let log = ShanghaiLogger.shared

    /// 定时刷新 Timer，每 2 秒同步一次显示器信息
    private var refreshTimer: Timer?

    /// 输入源名称映射表
    private let inputSourceNames: [Int: String] = [
        15: "DisplayPort",
        17: "HDMI-1",
        27: "USB-C",
    ]

    /// 输入源列表（与 InputSourceController 保持一致）
    let inputSources: [(vcpCode: Int, name: String)] = [
        (27, "USB-C"),
        (17, "HDMI"),
    ]

    // MARK: - 初始化

    init() {
        refreshDisplays()
    }

    // MARK: - 公开方法

    /// 刷新所有显示器信息
    func refreshDisplays() {
        let screens = NSScreen.screens
        var updatedDisplays: [DisplayInfo] = []

        for (index, screen) in screens.enumerated() {
            let displayId = index + 1
            let frame = screen.frame
            let isMain = (screen == NSScreen.main)
            let nameSuffix = isMain ? " [主屏幕]" : ""
            let brightness = brightnessController?.currentBrightness(for: displayId) ?? 50
            let volume = volumeController?.currentVolume(for: displayId) ?? 50

            let info = DisplayInfo(
                id: displayId,
                name: "显示器 \(displayId)\(nameSuffix)",
                resolution: "\(Int(frame.width)) × \(Int(frame.height))",
                brightness: brightness,
                volume: volume,
                currentInputName: "USB-C",
                isMain: isMain
            )
            updatedDisplays.append(info)
        }

        let target = SettingsModel.shared.volumeControlTarget
        let currentActiveId = ScreenLocator.currentDisplayIndex()

        DispatchQueue.main.async {
            self.displays = updatedDisplays
            self.activeDisplayId = currentActiveId

            // 根据音频目标同步当前显示的音量值
            if target == 3 {
                self.targetAudioVolume = CaryAudioController.shared.currentVolumePercentage
            } else if target == 1 {
                self.systemHardwareController?.getVolume { vol in
                    DispatchQueue.main.async {
                        self.targetAudioVolume = vol
                    }
                }
            } else {
                self.targetAudioVolume = self.volumeController?.currentVolume(for: currentActiveId) ?? 50
            }
        }
    }

    /// 设置指定显示器的亮度（由 SwiftUI Slider 驱动）
    func setBrightness(_ value: Int, for displayId: Int) {
        let clamped = max(0, min(100, value))
        if SettingsModel.shared.syncAllDisplaysBrightness {
            let count = NSScreen.screens.count
            for id in 1...max(1, count) {
                brightnessController?.setBrightness(displayId: id, brightness: clamped)
            }
            for idx in displays.indices {
                displays[idx].brightness = clamped
            }
            lastActionLog = "双屏同步亮度 → \(clamped)%"
            log.info("UI Brightness sync all: → \(clamped)%")
        } else {
            brightnessController?.setBrightness(displayId: displayId, brightness: clamped)
            if let idx = displays.firstIndex(where: { $0.id == displayId }) {
                displays[idx].brightness = clamped
            }
            lastActionLog = "亮度已调节至 \(clamped)%"
            log.info("UI Brightness adj: Display \(displayId) → \(clamped)%")
        }
    }

    /// 增加亮度（按钮触发）
    func increaseBrightness(for displayId: Int) {
        brightnessController?.increaseBrightness(displayId: displayId)
        let newVal = brightnessController?.currentBrightness(for: displayId) ?? 50
        if SettingsModel.shared.syncAllDisplaysBrightness {
            let count = NSScreen.screens.count
            for id in 1...max(1, count) where id != displayId {
                brightnessController?.setBrightness(displayId: id, brightness: newVal)
            }
            for idx in displays.indices {
                displays[idx].brightness = newVal
            }
            lastActionLog = "双屏同步亮度 + → \(newVal)%"
        } else {
            if let idx = displays.firstIndex(where: { $0.id == displayId }) {
                displays[idx].brightness = newVal
            }
            lastActionLog = "亮度 +5 → \(newVal)%"
        }
    }

    /// 降低亮度（按钮触发）
    func decreaseBrightness(for displayId: Int) {
        brightnessController?.decreaseBrightness(displayId: displayId)
        let newVal = brightnessController?.currentBrightness(for: displayId) ?? 50
        if SettingsModel.shared.syncAllDisplaysBrightness {
            let count = NSScreen.screens.count
            for id in 1...max(1, count) where id != displayId {
                brightnessController?.setBrightness(displayId: id, brightness: newVal)
            }
            for idx in displays.indices {
                displays[idx].brightness = newVal
            }
            lastActionLog = "双屏同步亮度 - → \(newVal)%"
        } else {
            if let idx = displays.firstIndex(where: { $0.id == displayId }) {
                displays[idx].brightness = newVal
            }
            lastActionLog = "亮度 -5 → \(newVal)%"
        }
    }

    /// 设置音量（由 SwiftUI Slider 驱动，自动路由当前配置目标）
    func setVolume(_ value: Int, for displayId: Int) {
        let target = SettingsModel.shared.volumeControlTarget
        let clamped = max(0, min(100, value))

        if target == 3 {
            // 控制 Cary Audio 网络播放器
            CaryAudioController.shared.setVolumeByPercentage(clamped) { [weak self] finalPct in
                DispatchQueue.main.async {
                    self?.targetAudioVolume = finalPct
                }
            }
            targetAudioVolume = clamped
        } else if target == 1 {
            // 控制 Mac 系统硬件
            systemHardwareController?.setVolume(clamped)
            targetAudioVolume = clamped
            if let idx = displays.firstIndex(where: { $0.id == displayId }) {
                displays[idx].volume = clamped
            }
        } else {
            // 控制外接显示器 DDC (0: 仅外接显示器, 2: 双屏联动)
            volumeController?.setVolume(displayId: displayId, volume: clamped)
            if target == 2 {
                systemHardwareController?.setVolume(clamped)
            }
            targetAudioVolume = clamped
            if let idx = displays.firstIndex(where: { $0.id == displayId }) {
                displays[idx].volume = clamped
            }
        }

        lastActionLog = "音量已调节至 \(clamped)%"
        log.info("UI Volume adj: Display \(displayId) [Target:\(target)] → \(clamped)%")
    }

    /// 增加音量（按钮触发）
    func increaseVolume(for displayId: Int) {
        let target = SettingsModel.shared.volumeControlTarget
        let step = SettingsModel.shared.volumeStep
        if target == 3 {
            CaryAudioController.shared.increaseVolume(step: step) { [weak self] newPct in
                DispatchQueue.main.async {
                    let pct = newPct >= 0 ? newPct : CaryAudioController.shared.currentVolumePercentage
                    self?.targetAudioVolume = pct
                    self?.lastActionLog = "音量 +\(step) → \(pct)%"
                }
            }
        } else if target == 1 {
            systemHardwareController?.increaseVolume { [weak self] newVol in
                DispatchQueue.main.async {
                    self?.targetAudioVolume = newVol
                    if let idx = self?.displays.firstIndex(where: { $0.id == displayId }) {
                        self?.displays[idx].volume = newVol
                    }
                    self?.lastActionLog = "音量 +\(step) → \(newVol)%"
                }
            }
        } else {
            volumeController?.increaseVolume(displayId: displayId)
            let newVal = volumeController?.currentVolume(for: displayId) ?? 50
            if target == 2 {
                systemHardwareController?.increaseVolume { _ in }
            }
            targetAudioVolume = newVal
            if let idx = displays.firstIndex(where: { $0.id == displayId }) {
                displays[idx].volume = newVal
            }
            lastActionLog = "音量 +\(step) → \(newVal)%"
        }
    }

    /// 降低音量（按钮触发）
    func decreaseVolume(for displayId: Int) {
        let target = SettingsModel.shared.volumeControlTarget
        let step = SettingsModel.shared.volumeStep
        if target == 3 {
            CaryAudioController.shared.decreaseVolume(step: step) { [weak self] newPct in
                DispatchQueue.main.async {
                    let pct = newPct >= 0 ? newPct : CaryAudioController.shared.currentVolumePercentage
                    self?.targetAudioVolume = pct
                    self?.lastActionLog = "音量 -\(step) → \(pct)%"
                }
            }
        } else if target == 1 {
            systemHardwareController?.decreaseVolume { [weak self] newVol in
                DispatchQueue.main.async {
                    self?.targetAudioVolume = newVol
                    if let idx = self?.displays.firstIndex(where: { $0.id == displayId }) {
                        self?.displays[idx].volume = newVol
                    }
                    self?.lastActionLog = "音量 -\(step) → \(newVol)%"
                }
            }
        } else {
            volumeController?.decreaseVolume(displayId: displayId)
            let newVal = volumeController?.currentVolume(for: displayId) ?? 50
            if target == 2 {
                systemHardwareController?.decreaseVolume { _ in }
            }
            targetAudioVolume = newVal
            if let idx = displays.firstIndex(where: { $0.id == displayId }) {
                displays[idx].volume = newVal
            }
            lastActionLog = "音量 -\(step) → \(newVal)%"
        }
    }

    /// 切换输入源
    func switchInput(for displayId: Int) {
        if SettingsModel.shared.syncAllDisplaysBrightness {
            inputSourceController?.switchInputAll(baseDisplayId: displayId)
            lastActionLog = "双屏信号源已同步切换"
        } else {
            inputSourceController?.switchInput(displayId: displayId)
            lastActionLog = "输入源已切换"
        }
    }

    /// 启动定时刷新
    func startPeriodicRefresh() {
        refreshTimer?.invalidate()
        refreshTimer = Timer.scheduledTimer(withTimeInterval: 2.0, repeats: true) { [weak self] _ in
            self?.refreshDisplays()
        }
    }

    /// 停止定时刷新
    func stopPeriodicRefresh() {
        refreshTimer?.invalidate()
        refreshTimer = nil
    }
}
