//
//  BrightnessController.swift
//  DisplayToolbox
//
//  核心职责：管理外接显示器的硬件亮度状态，通过 m1ddc 命令行工具发送 DDC/CI
//  协议指令至显示器的 I2C 总线。内置防抖（Throttle）引擎，防止高频按键造成
//  I2C 总线过载。
//
//

import Foundation
import Cocoa
import CoreGraphics

// MARK: - 苹果内置屏幕原生背光控制器 (通过 DisplayServices)
class BuiltinDisplayController {
    static let shared = BuiltinDisplayController()

    private typealias DisplayServicesGetBrightnessFunc = @convention(c) (CGDirectDisplayID, UnsafeMutablePointer<Float>) -> Int32
    private typealias DisplayServicesSetBrightnessFunc = @convention(c) (CGDirectDisplayID, Float) -> Int32

    private var getBrightnessFunc: DisplayServicesGetBrightnessFunc?
    private var setBrightnessFunc: DisplayServicesSetBrightnessFunc?

    private init() {
        if let handle = dlopen("/System/Library/PrivateFrameworks/DisplayServices.framework/DisplayServices", RTLD_LAZY) {
            if let getSym = dlsym(handle, "DisplayServicesGetBrightness") {
                getBrightnessFunc = unsafeBitCast(getSym, to: DisplayServicesGetBrightnessFunc.self)
            }
            if let setSym = dlsym(handle, "DisplayServicesSetBrightness") {
                setBrightnessFunc = unsafeBitCast(setSym, to: DisplayServicesSetBrightnessFunc.self)
            }
        }
    }

    /// 获取内置屏幕当前物理背光亮度 (0-100)
    func getBrightness(displayId: CGDirectDisplayID) -> Int {
        var val: Float = 0.5
        if let getFunc = getBrightnessFunc {
            let res = getFunc(displayId, &val)
            if res == 0 {
                return max(0, min(100, Int(round(val * 100))))
            }
        }
        return 50
    }

    /// 设定内置屏幕物理背光亮度 (0-100)
    func setBrightness(displayId: CGDirectDisplayID, brightness: Int) {
        let clamped = max(0, min(100, brightness))
        let floatVal = Float(clamped) / 100.0
        if let setFunc = setBrightnessFunc {
            _ = setFunc(displayId, floatVal)
        }
    }
}

class BrightnessController {

    // MARK: - 动态配置（从 SettingsModel 读取，用户可自定义）

    /// m1ddc 命令行工具的绝对路径
    private var m1ddcPath: String { SettingsModel.shared.m1ddcPath }

    /// 防抖窗口期（单位：秒）
    private var throttleInterval: TimeInterval { Double(SettingsModel.shared.throttleDelay) / 1000.0 }

    /// 每次按键的亮度变化步长
    private var brightnessStep: Int { SettingsModel.shared.brightnessStep }

    /// 亮度最小值
    private var brightnessMin: Int { SettingsModel.shared.brightnessMin }

    /// 亮度最大值
    private var brightnessMax: Int { SettingsModel.shared.brightnessMax }

    // MARK: - 内部状态

    /// 每个显示器的当前亮度缓存
    /// Key: 显示器索引（1-based，对应 m1ddc 的 display 参数）
    /// Value: 当前亮度值 (0-100)
    private var brightnessCache: [Int: Int] = [:]

    /// 每个显示器的节流 Timer（尾部触发，写入最新值）
    private var throttleTimers: [Int: Timer] = [:]

    /// 每个显示器上次硬件写入的时间（用于判断是否在冷却期内）
    private var lastWriteTime: [Int: Date] = [:]

    /// 每个显示器待写入的最新目标值（节流期间暂存）
    private var pendingBrightness: [Int: Int] = [:]

    /// 串行队列，保护所有内部状态的线程安全
    private let stateQueue = DispatchQueue(label: "com.smartdisplayswitcher.brightness.state")

    /// 上海时区日志器
    private let log = ShanghaiLogger.shared

    /// 标记是否已经从硬件读取过初始亮度
    private var initializedDisplays: Set<Int> = []

    // MARK: - 公开接口

    private func roundToStep(_ current: Int, step: Int) -> Int {
        let remainder = current % step
        if remainder > (step / 2) {
            return current + (step - remainder)
        } else {
            return current - remainder
        }
    }

    /// 增加指定显示器的亮度（+step）
    func increaseBrightness(displayId: Int) {
        stateQueue.sync {
            ensureInitialized(displayId: displayId)
            let current = brightnessCache[displayId] ?? 50
            let base = roundToStep(current, step: brightnessStep)
            let target = min(base + brightnessStep, brightnessMax)
            brightnessCache[displayId] = target
            log.info("亮度调节: 显示器 \(displayId) | \(current) → (base: \(base)) → \(target)")
            immediateOrThrottledWrite(displayId: displayId, brightness: target)
        }
    }

    /// 降低指定显示器的亮度（-step）
    func decreaseBrightness(displayId: Int) {
        stateQueue.sync {
            ensureInitialized(displayId: displayId)
            let current = brightnessCache[displayId] ?? 50
            let base = roundToStep(current, step: brightnessStep)
            let target = max(base - brightnessStep, brightnessMin)
            brightnessCache[displayId] = target
            log.info("亮度调节: 显示器 \(displayId) | \(current) → (base: \(base)) → \(target)")
            immediateOrThrottledWrite(displayId: displayId, brightness: target)
        }
    }

    /// 直接设置指定显示器的目标亮度（滑块拖拽触发）
    func setBrightness(displayId: Int, brightness: Int) {
        stateQueue.sync {
            ensureInitialized(displayId: displayId)
            let target = max(brightnessMin, min(brightness, brightnessMax))
            brightnessCache[displayId] = target
            log.info("亮度设置: 显示器 \(displayId) → \(target)")
            immediateOrThrottledWrite(displayId: displayId, brightness: target)
        }
    }

    /// 获取指定显示器的当前亮度值（从内存缓存读取）
    func currentBrightness(for displayId: Int) -> Int {
        return stateQueue.sync {
            return brightnessCache[displayId] ?? 50
        }
    }

    /// 主动初始化指定显示器的亮度缓存
    @discardableResult
    func initializeDisplay(displayId: Int) -> Int {
        return stateQueue.sync {
            ensureInitialized(displayId: displayId)
            return brightnessCache[displayId] ?? 50
        }
    }

    /// 强制从硬件重新读取亮度值（忽略缓存）
    @discardableResult
    func forceReadFromHardware(displayId: Int) -> Int {
        return stateQueue.sync {
            let value = readCurrentBrightnessFromHardware(displayId: displayId)
            brightnessCache[displayId] = value
            initializedDisplays.insert(displayId)
            log.info("Forced hardware read: Display \(displayId) → 亮度 \(value)")
            return value
        }
    }

    // MARK: - 立即写入 + 节流引擎

    /// 立即写入 + 尾部节流策略：
    ///
    /// ┌──────────────────────────────────────────────────────────────────┐
    /// │  用户按键时序示例（throttle = 150ms）：                           │
    /// │                                                                  │
    /// │  t=0ms   按键1 → 立即写入 brightness=55  (首次，无冷却期)     │
    /// │  t=50ms  按键2 → 暂存 pending=60         ⏳ (冷却期内)           │
    /// │  t=100ms 按键3 → 暂存 pending=65         ⏳ (冷却期内，覆盖)     │
    /// │  t=150ms Timer  → 写入 brightness=65     (冷却结束，最新值)   │
    /// │  t=200ms 按键4 → 立即写入 brightness=70  (新的冷却期开始)     │
    /// │                                                                  │
    /// │  效果：首次按键零延迟，连续按键不过载 I²C 总线                    │
    /// └──────────────────────────────────────────────────────────────────┘
    ///
    /// 必须在 stateQueue 中调用。
    private func immediateOrThrottledWrite(displayId: Int, brightness: Int) {
        let now = Date()
        let lastWrite = lastWriteTime[displayId]
        let elapsed = lastWrite.map { now.timeIntervalSince($0) } ?? .infinity

        if elapsed >= throttleInterval {
            // 冷却期已过（或首次写入）→ 立即写入
            lastWriteTime[displayId] = now
            pendingBrightness[displayId] = nil
            throttleTimers[displayId]?.invalidate()
            throttleTimers[displayId] = nil

            log.info("Immediate write: Display \(displayId) → 亮度 \(brightness)")
            executeM1ddcSetBrightness(displayId: displayId, brightness: brightness)
        } else {
            // 在冷却期内 → 暂存最新值，安排尾部 Timer
            pendingBrightness[displayId] = brightness

            // 如果尾部 Timer 已存在，不重建（让它按原定时间触发）
            if throttleTimers[displayId] == nil {
                let remaining = throttleInterval - elapsed

                DispatchQueue.main.async { [weak self] in
                    guard let self = self else { return }
                    let timer = Timer.scheduledTimer(withTimeInterval: remaining, repeats: false) { [weak self] _ in
                        guard let self = self else { return }
                        self.stateQueue.sync {
                            if let pending = self.pendingBrightness[displayId] {
                                self.lastWriteTime[displayId] = Date()
                                self.pendingBrightness[displayId] = nil
                                self.throttleTimers[displayId] = nil
                                self.log.info("Throttled write: Display \(displayId) → 亮度 \(pending)")
                                self.executeM1ddcSetBrightness(displayId: displayId, brightness: pending)
                            }
                        }
                    }
                    self.stateQueue.sync {
                        self.throttleTimers[displayId] = timer
                    }
                }
            }
        }
    }

    // MARK: - 初始化辅助

    /// 确保指定显示器的亮度缓存已初始化。
    /// 首次操作时，从硬件读取当前亮度值作为基准。
    ///
    /// 必须在 stateQueue 中调用。
    private func ensureInitialized(displayId: Int) {
        guard !initializedDisplays.contains(displayId) else { return }
        initializedDisplays.insert(displayId)

        // 从硬件读取当前亮度
        let hardwareBrightness = readCurrentBrightnessFromHardware(displayId: displayId)
        brightnessCache[displayId] = hardwareBrightness
        log.info("显示器 \(displayId) 初始化完成，硬件亮度读取值: \(hardwareBrightness)")
    }

    // MARK: - m1ddc 底层调用

    /// 从硬件读取当前亮度值。
    ///
    /// 命令格式: `m1ddc display <id> get luminance`
    ///
    /// - Parameter displayId: 显示器索引（1-based）
    /// - Returns: 当前亮度值 (0-100)，读取失败时返回 50（安全默认值）
    private func readCurrentBrightnessFromHardware(displayId: Int) -> Int {
        // 如果是内置屏幕，调用苹果官方 DisplayServices 读取背光
        if ScreenLocator.isBuiltinDisplay(displayIndex: displayId) {
            let screenNum = ScreenLocator.screenNumber(for: displayId)
            let val = BuiltinDisplayController.shared.getBrightness(displayId: screenNum)
            log.info("内置屏幕硬件亮度读取成功: \(val)%")
            return val
        }

        let vcpParam = SettingsModel.shared.brightnessVcpParam
        let arguments = ["display", "\(displayId)", "get", vcpParam]

        // log.info("执行 m1ddc 读取: \(m1ddcPath) \(arguments.joined(separator: " "))")

        let process = Process()
        process.executableURL = URL(fileURLWithPath: m1ddcPath)
        process.arguments = arguments

        let pipe = Pipe()
        process.standardOutput = pipe
        process.standardError = Pipe()

        do {
            try process.run()
            process.waitUntilExit()

            let data = pipe.fileHandleForReading.readDataToEndOfFile()
            if let output = String(data: data, encoding: .utf8)?.trimmingCharacters(in: .whitespacesAndNewlines),
               let value = Int(output) {
                // log.info("m1ddc 读取成功: \(vcpParam) = \(value)")
                return max(brightnessMin, min(value, brightnessMax))
            } else {
                // log.error("m1ddc 读取返回了无法解析的值，使用默认值 50")
                return 50
            }
        } catch {
            log.error("m1ddc 读取失败: \(error.localizedDescription)，使用默认值 50")
            return 50
        }
    }

    /// 通过 m1ddc 设置显示器亮度。
    ///
    /// 命令格式: `m1ddc display <id> set luminance <value>`
    ///
    /// 在后台线程执行，避免阻塞主线程（I2C 通信可能需要 40-80ms）。
    ///
    /// - Parameters:
    ///   - displayId: 显示器索引（1-based）
    ///   - brightness: 目标亮度值 (0-100)
    private func executeM1ddcSetBrightness(displayId: Int, brightness: Int) {
        // 如果是内置屏幕，调用苹果官方 DisplayServices 设置物理背光
        if ScreenLocator.isBuiltinDisplay(displayIndex: displayId) {
            let screenNum = ScreenLocator.screenNumber(for: displayId)
            BuiltinDisplayController.shared.setBrightness(displayId: screenNum, brightness: brightness)
            log.info("内置屏幕硬件背光写入成功: \(brightness)%")
            return
        }

        let vcpParam = SettingsModel.shared.brightnessVcpParam
        let arguments = ["display", "\(displayId)", "set", vcpParam, "\(brightness)"]

        log.info("m1ddc write: \(m1ddcPath) \(arguments.joined(separator: " "))")

        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            guard let self = self else { return }

            let process = Process()
            process.executableURL = URL(fileURLWithPath: self.m1ddcPath)
            process.arguments = arguments
            process.standardOutput = Pipe()
            process.standardError = Pipe()

            do {
                try process.run()
                process.waitUntilExit()

                let exitCode = process.terminationStatus
                if exitCode == 0 {
                    self.log.info("m1ddc brightness write success: Display \(displayId) → \(brightness)")
                } else {
                    self.log.error("m1ddc 非零退出码: \(exitCode)，显示器 \(displayId)")
                }
            } catch {
                self.log.error("m1ddc 执行异常: \(error.localizedDescription)")
            }
        }
    }
}
//
//  VolumeController.swift
//  DisplayToolbox
//
//  核心职责：管理外接显示器的硬件音量状态，通过 m1ddc 命令行工具发送 DDC/CI
//  协议指令至显示器的 I2C 总线。内置防抖（Throttle）引擎，防止高频按键造成
//  I2C 总线过载。
//

import Foundation

class VolumeController {

    // MARK: - 动态配置（从 SettingsModel 读取，用户可自定义）

    private var m1ddcPath: String { SettingsModel.shared.m1ddcPath }
    private var throttleInterval: TimeInterval { Double(SettingsModel.shared.throttleDelay) / 1000.0 }
    
    /// 音量变化步长
    private var volumeStep: Int { SettingsModel.shared.volumeStep }
    private var volumeMin: Int { 0 }
    private var volumeMax: Int { 100 }

    // MARK: - 内部状态

    private var volumeCache: [Int: Int] = [:]
    private var preMuteVolumeCache: [Int: Int] = [:] // 用于存储静音前的音量
    private var throttleTimers: [Int: Timer] = [:]
    private var lastWriteTime: [Int: Date] = [:]
    private var pendingVolume: [Int: Int] = [:]

    private let stateQueue = DispatchQueue(label: "com.displaytoolbox.volume.state")
    private let log = ShanghaiLogger.shared
    private var initializedDisplays: Set<Int> = []

    // MARK: - 公开接口

    private func roundToStep(_ current: Int, step: Int) -> Int {
        let remainder = current % step
        if remainder > (step / 2) {
            return current + (step - remainder)
        } else {
            return current - remainder
        }
    }

    func increaseVolume(displayId: Int) {
        stateQueue.sync {
            ensureInitialized(displayId: displayId)
            let current = volumeCache[displayId] ?? 50
            let base = roundToStep(current, step: volumeStep)
            let target = min(base + volumeStep, volumeMax)
            volumeCache[displayId] = target
            preMuteVolumeCache[displayId] = target // 调整音量自动解除静音预备
            log.info("Volume adj: Display \(displayId) | \(current) → (base: \(base)) → \(target)")
            immediateOrThrottledWrite(displayId: displayId, volume: target)
        }
    }

    func decreaseVolume(displayId: Int) {
        stateQueue.sync {
            ensureInitialized(displayId: displayId)
            let current = volumeCache[displayId] ?? 50
            let base = roundToStep(current, step: volumeStep)
            let target = max(base - volumeStep, volumeMin)
            volumeCache[displayId] = target
            preMuteVolumeCache[displayId] = target
            log.info("Volume adj: Display \(displayId) | \(current) → (base: \(base)) → \(target)")
            immediateOrThrottledWrite(displayId: displayId, volume: target)
        }
    }
    
    /// 直接设置指定显示器的目标音量（滑块拖拽触发）
    func setVolume(displayId: Int, volume: Int) {
        stateQueue.sync {
            ensureInitialized(displayId: displayId)
            let target = max(volumeMin, min(volume, volumeMax))
            volumeCache[displayId] = target
            preMuteVolumeCache[displayId] = target
            log.info("Volume set: Display \(displayId) → \(target)")
            immediateOrThrottledWrite(displayId: displayId, volume: target)
        }
    }

    @discardableResult
    func toggleMute(displayId: Int) -> Int {
        return stateQueue.sync {
            ensureInitialized(displayId: displayId)
            let current = volumeCache[displayId] ?? 50
            
            if current > 0 {
                // 当前非静音，执行静音
                preMuteVolumeCache[displayId] = current
                volumeCache[displayId] = 0
                log.info("Volume mute: Display \(displayId) | \(current) → 0")
                immediateOrThrottledWrite(displayId: displayId, volume: 0)
                return 0
            } else {
                // 当前已静音，恢复音量
                let target = preMuteVolumeCache[displayId] ?? 50
                // 如果之前也就是 0，为了能听见，恢复到 10
                let restoreTarget = target > 0 ? target : 10
                volumeCache[displayId] = restoreTarget
                log.info("Volume restore: Display \(displayId) | 0 → \(restoreTarget)")
                immediateOrThrottledWrite(displayId: displayId, volume: restoreTarget)
                return restoreTarget
            }
        }
    }

    func currentVolume(for displayId: Int) -> Int {
        return stateQueue.sync { volumeCache[displayId] ?? 50 }
    }

    @discardableResult
    func initializeDisplay(displayId: Int) -> Int {
        return stateQueue.sync {
            ensureInitialized(displayId: displayId)
            return volumeCache[displayId] ?? 50
        }
    }

    @discardableResult
    func forceReadFromHardware(displayId: Int) -> Int {
        return stateQueue.sync {
            let value = readCurrentVolumeFromHardware(displayId: displayId)
            volumeCache[displayId] = value
            initializedDisplays.insert(displayId)
            log.info("Forced hardware read: Display \(displayId) → 音量 \(value)")
            return value
        }
    }

    // MARK: - 立即写入 + 节流引擎

    private func immediateOrThrottledWrite(displayId: Int, volume: Int) {
        pendingVolume[displayId] = volume
        let now = Date()
        let last = lastWriteTime[displayId] ?? Date.distantPast

        if now.timeIntervalSince(last) >= throttleInterval {
            throttleTimers[displayId]?.invalidate()
            throttleTimers[displayId] = nil
            executeWrite(displayId: displayId, volume: volume)
        } else {
            if throttleTimers[displayId] == nil {
                let timer = Timer(timeInterval: throttleInterval, repeats: false) { [weak self] _ in
                    self?.stateQueue.sync {
                        if let finalVol = self?.pendingVolume[displayId] {
                            self?.executeWrite(displayId: displayId, volume: finalVol)
                        }
                        self?.throttleTimers[displayId] = nil
                    }
                }
                RunLoop.main.add(timer, forMode: .common)
                throttleTimers[displayId] = timer
            }
        }
    }

    private func executeWrite(displayId: Int, volume: Int) {
        if ScreenLocator.isBuiltinDisplay(displayIndex: displayId) {
            // 内置屏幕无外接 DDC 音量硬件，跳过 m1ddc 指令以防误调外接屏幕
            return
        }

        lastWriteTime[displayId] = Date()
        pendingVolume.removeValue(forKey: displayId)
        
        log.info("Immediate write: Display \(displayId) → 音量 \(volume)")
        
        let path = m1ddcPath
        DispatchQueue.global(qos: .userInitiated).async {
            let process = Process()
            process.executableURL = URL(fileURLWithPath: path)
            process.arguments = ["display", String(displayId), "set", "volume", String(volume)]
            
            let pipe = Pipe()
            process.standardOutput = pipe
            process.standardError = pipe
            
            do {
                self.log.info("m1ddc write: \(path) \(process.arguments!.joined(separator: " "))")
                try process.run()
                process.waitUntilExit()
                
                if process.terminationStatus != 0 {
                    self.log.error("m1ddc 非零退出码: \(process.terminationStatus)，显示器 \(displayId)")
                }
            } catch {
                self.log.error("m1ddc 写入失败: \(error.localizedDescription)")
            }
        }
    }

    // MARK: - 辅助方法

    private func ensureInitialized(displayId: Int) {
        if !initializedDisplays.contains(displayId) {
            let val = readCurrentVolumeFromHardware(displayId: displayId)
            volumeCache[displayId] = val
            preMuteVolumeCache[displayId] = val
            initializedDisplays.insert(displayId)
            log.info("显示器 \(displayId) 初始化完成，硬件音量读取值: \(val)")
        }
    }

    private func readCurrentVolumeFromHardware(displayId: Int) -> Int {
        if ScreenLocator.isBuiltinDisplay(displayIndex: displayId) {
            return 50
        }

        let path = m1ddcPath
        let process = Process()
        process.executableURL = URL(fileURLWithPath: path)
        process.arguments = ["display", String(displayId), "get", "volume"]

        let pipe = Pipe()
        process.standardOutput = pipe
        process.standardError = pipe

        do {
            // log.info("执行 m1ddc 读取: \(path) \(process.arguments!.joined(separator: " "))")
            try process.run()
            process.waitUntilExit()

            let data = pipe.fileHandleForReading.readDataToEndOfFile()
            if let output = String(data: data, encoding: .utf8) {
                if let vol = parseM1ddcOutput(output) {
                    // log.info("m1ddc 读取成功: volume = \(vol)")
                    return vol
                }
            }
        } catch {
            log.error("m1ddc 读取失败: \(error.localizedDescription)")
        }
        
        // log.error("m1ddc 读取返回了无法解析的值，使用默认值 50")
        return 50
    }

    private func parseM1ddcOutput(_ output: String) -> Int? {
        let trimmed = output.trimmingCharacters(in: .whitespacesAndNewlines)
        if let directVal = Int(trimmed) {
            return directVal
        }

        // m1ddc 某些版本输出可能包含标签，例如：
        // "VCP control 62: current: 50, max: 100\n"
        let pattern = "current:\\s*(\\d+)"
        if let regex = try? NSRegularExpression(pattern: pattern, options: .caseInsensitive) {
            let nsRange = NSRange(trimmed.startIndex..<trimmed.endIndex, in: trimmed)
            if let match = regex.firstMatch(in: trimmed, options: [], range: nsRange) {
                if let range = Range(match.range(at: 1), in: trimmed) {
                    return Int(trimmed[range])
                }
            }
        }
        return nil
    }
}

import Foundation
import Network

class CaryAudioController {
    static let shared = CaryAudioController()

    private var connection: NWConnection?
    private let queue = DispatchQueue(label: "com.displaytoolbox.caryaudio", qos: .userInitiated)
    
    private(set) var currentVolume: Int = 0
    private(set) var isConnected: Bool = false
    private var isConnecting: Bool = false
    
    /// 目标 IP 地址记录
    private var targetIP: String = ""
    
    /// 保活心跳定时器（每 15 秒 ping 一次 AiOS）
    private var heartbeatTimer: DispatchSourceTimer?
    
    /// 自动重连定时器
    private var reconnectTimer: DispatchSourceTimer?
    
    /// 命令串行发送队列，保证 MPD 单通道文本协议顺序
    private var pendingCommands: [(command: String, completion: ((String) -> Void)?)] = []
    private var isProcessingCommand: Bool = false
    
    /// 命令超时监控定时器
    private var commandTimeoutWorkItem: DispatchWorkItem?

    /// 静音前音量记录
    private var preMuteVolumePct: Int? = nil

    private init() {
        // 监听 Mac 系统休眠唤醒通知，唤醒后立即主动重建与 AiOS 的连接
        NSWorkspace.shared.notificationCenter.addObserver(
            self,
            selector: #selector(handleSystemWake),
            name: NSWorkspace.didWakeNotification,
            object: nil
        )
    }

    @objc private func handleSystemWake() {
        ShanghaiLogger.shared.info("系统从休眠中唤醒，重新连接 Cary Audio (AiOS)...")
        queue.async { [weak self] in
            guard let self = self else { return }
            self.reconnect(force: true)
        }
    }

    func connect(ip: String, completion: ((Bool) -> Void)? = nil) {
        queue.async { [weak self] in
            guard let self = self else {
                completion?(false)
                return
            }
            
            let trimmedIP = ip.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !trimmedIP.isEmpty else {
                ShanghaiLogger.shared.warning("Cary Audio IP 为空，取消连接")
                completion?(false)
                return
            }
            
            self.targetIP = trimmedIP
            self.startConnection(ip: trimmedIP, completion: completion)
        }
    }

    private func startConnection(ip: String, completion: ((Bool) -> Void)? = nil) {
        if isConnecting {
            ShanghaiLogger.shared.info("Cary Audio 正在连接中，忽略重复连接请求")
            completion?(false)
            return
        }

        // 取消旧连接
        cleanupConnection()

        isConnecting = true
        let host = NWEndpoint.Host(ip)
        let port = NWEndpoint.Port(integerLiteral: 6600)
        
        // 开启底层 TCP Keepalive 保活
        let tcpOptions = NWProtocolTCP.Options()
        tcpOptions.enableKeepalive = true
        tcpOptions.keepaliveIdle = 10     // 10 秒无数据开始探测
        tcpOptions.keepaliveInterval = 5 // 5 秒探测一次
        tcpOptions.keepaliveCount = 3    // 3 次失败判定断开
        let parameters = NWParameters(tls: nil, tcp: tcpOptions)
        
        let newConnection = NWConnection(host: host, port: port, using: parameters)
        self.connection = newConnection
        
        newConnection.stateUpdateHandler = { [weak self] state in
            guard let self = self else { return }
            self.queue.async {
                switch state {
                case .ready:
                    ShanghaiLogger.shared.info("Cary Audio (AiOS) 套接字连接成功: \(ip):6600")
                    self.isConnected = true
                    self.isConnecting = false
                    self.stopReconnectTimer()
                    self.receiveInitialHandshake()
                    self.startHeartbeat()
                    completion?(true)
                    // 处理在断开期间累积的指令
                    self.processNextCommand()

                case .failed(let error):
                    ShanghaiLogger.shared.error("Cary Audio 套接字连接失败: \(error)")
                    self.handleConnectionDrop()
                    completion?(false)

                case .waiting(let error):
                    ShanghaiLogger.shared.error("Cary Audio 套接字等待中/超时: \(error)")
                    self.handleConnectionDrop()
                    completion?(false)

                case .cancelled:
                    self.isConnected = false
                    self.isConnecting = false
                    completion?(false)

                default:
                    break
                }
            }
        }
        
        newConnection.start(queue: queue)
    }

    func disconnect() {
        queue.async { [weak self] in
            guard let self = self else { return }
            ShanghaiLogger.shared.info("手动断开 Cary Audio 连接")
            self.stopHeartbeat()
            self.stopReconnectTimer()
            self.cleanupConnection()
            self.isConnected = false
            self.isConnecting = false
        }
    }

    private func cleanupConnection() {
        connection?.stateUpdateHandler = nil
        connection?.cancel()
        connection = nil
    }

    private func handleConnectionDrop() {
        isConnected = false
        isConnecting = false
        cleanupConnection()
        // 触发自动重连机制
        scheduleReconnect()
    }

    private func scheduleReconnect() {
        guard !targetIP.isEmpty else { return }
        if reconnectTimer != nil { return } // 已在等待重连中

        ShanghaiLogger.shared.info("Cary Audio 将在 5 秒后尝试自动重新连接...")
        let timer = DispatchSource.makeTimerSource(queue: queue)
        timer.schedule(deadline: .now() + 5.0)
        timer.setEventHandler { [weak self] in
            guard let self = self else { return }
            self.stopReconnectTimer()
            if !self.isConnected && !self.isConnecting && !self.targetIP.isEmpty {
                ShanghaiLogger.shared.info("执行自动重连 Cary Audio (AiOS): \(self.targetIP)...")
                self.startConnection(ip: self.targetIP)
            }
        }
        timer.resume()
        self.reconnectTimer = timer
    }

    private func stopReconnectTimer() {
        reconnectTimer?.cancel()
        reconnectTimer = nil
    }

    func reconnect(force: Bool = false) {
        queue.async { [weak self] in
            guard let self = self else { return }
            let ip = self.targetIP.isEmpty ? SettingsModel.shared.caryAudioIP : self.targetIP
            guard !ip.isEmpty else { return }
            if force || !self.isConnected {
                self.startConnection(ip: ip)
            }
        }
    }

    // MARK: - 定时 Ping 保活机制 (Heartbeat)

    /// 启动定时 ping 保活定时器（每 15 秒向 AiOS 发送 ping 命令以防止连接被服务端超时关闭）
    private func startHeartbeat() {
        stopHeartbeat()
        let timer = DispatchSource.makeTimerSource(queue: queue)
        // 15 秒间隔触发一次 ping 保活
        timer.schedule(deadline: .now() + 15.0, repeating: 15.0)
        timer.setEventHandler { [weak self] in
            guard let self = self else { return }
            self.sendHeartbeatPing()
        }
        timer.resume()
        self.heartbeatTimer = timer
        ShanghaiLogger.shared.info("Cary Audio (AiOS) 15s 定时 Ping 保活机制已启动")
    }

    private func stopHeartbeat() {
        heartbeatTimer?.cancel()
        heartbeatTimer = nil
    }

    /// 发送保活心跳
    private func sendHeartbeatPing() {
        guard isConnected else {
            // 如果心跳时发现断开了，立即重连
            scheduleReconnect()
            return
        }

        // 发送 MPD 标准 ping 指令
        // ShanghaiLogger.shared.debug("发送 AiOS 心跳 ping...")
        sendCommandInternal("ping") { [weak self] response in
            guard let self = self else { return }
            if !response.contains("OK") {
                ShanghaiLogger.shared.warning("AiOS 心跳未收到预期 OK: \(response)，准备重置连接...")
                self.handleConnectionDrop()
            }
        }
    }

    private func receiveInitialHandshake() {
        // TCP 建立时 Cary 会主动发 "OK MPD 0.35\n" 等问候响应
        connection?.receive(minimumIncompleteLength: 1, maximumLength: 1024) { [weak self] data, _, _, _ in
            guard let self = self else { return }
            if let data = data, let line = String(data: data, encoding: .utf8) {
                ShanghaiLogger.shared.info("Cary handshake: \(line.trimmingCharacters(in: .newlines))")
            }
            self.syncStatus()
        }
    }

    // MARK: - 命令排队与发送引擎 (带 3 秒超时监控)

    func sendCommand(_ command: String, completion: ((String) -> Void)? = nil) {
        queue.async { [weak self] in
            guard let self = self else { return }
            self.sendCommandInternal(command, completion: completion)
        }
    }

    private func sendCommandInternal(_ command: String, completion: ((String) -> Void)? = nil) {
        // 如果当前未连接，先自动发起重连，并将命令排入队列
        if !isConnected {
            ShanghaiLogger.shared.warning("Cary 未连接，正在触发连接并排队命令: \(command)")
            pendingCommands.append((command: command, completion: completion))
            if !isConnecting {
                let ip = targetIP.isEmpty ? SettingsModel.shared.caryAudioIP : targetIP
                if !ip.isEmpty {
                    startConnection(ip: ip)
                }
            }
            return
        }

        pendingCommands.append((command: command, completion: completion))
        processNextCommand()
    }

    private func processNextCommand() {
        guard isConnected, !isProcessingCommand, !pendingCommands.isEmpty else { return }

        let item = pendingCommands.removeFirst()
        isProcessingCommand = true

        let payload = item.command + "\n"
        guard let data = payload.data(using: .utf8) else {
            isProcessingCommand = false
            item.completion?("")
            processNextCommand()
            return
        }

        // 设置 3 秒命令超时定时器，防止网络僵死时挂死队列
        commandTimeoutWorkItem?.cancel()
        let timeoutItem = DispatchWorkItem { [weak self] in
            guard let self = self else { return }
            ShanghaiLogger.shared.error("Cary 命令 (\(item.command)) 执行超时 (3s)，判定套接字挂死，重置连接...")
            self.isProcessingCommand = false
            item.completion?("")
            self.handleConnectionDrop()
        }
        commandTimeoutWorkItem = timeoutItem
        queue.asyncAfter(deadline: .now() + 3.0, execute: timeoutItem)

        connection?.send(content: data, completion: .contentProcessed { [weak self] error in
            guard let self = self else { return }
            self.queue.async {
                if let error = error {
                    ShanghaiLogger.shared.error("Cary Cmd (\(item.command)) 发送失败: \(error)")
                    self.commandTimeoutWorkItem?.cancel()
                    self.isProcessingCommand = false
                    item.completion?("")
                    self.handleConnectionDrop()
                    return
                }

                self.receiveTillOK(buffer: "") { response in
                    self.queue.async {
                        self.commandTimeoutWorkItem?.cancel()
                        self.isProcessingCommand = false
                        item.completion?(response)
                        // 发送下一条指令
                        self.processNextCommand()
                    }
                }
            }
        })
    }

    // 循环接收直到碰到 OK\n 或 ACK\n
    private func receiveTillOK(buffer: String, completion: @escaping (String) -> Void) {
        connection?.receive(minimumIncompleteLength: 1, maximumLength: 4096) { [weak self] data, _, isComplete, error in
            guard let self = self else { return }
            self.queue.async {
                if let error = error {
                    ShanghaiLogger.shared.error("Cary 接收出错: \(error)")
                    completion(buffer)
                    return
                }

                guard let data = data, let str = String(data: data, encoding: .utf8) else {
                    if isComplete {
                        completion(buffer)
                    }
                    return
                }

                let newBuffer = buffer + str
                if newBuffer.contains("OK\n") || newBuffer.contains("ACK") {
                    completion(newBuffer)
                } else {
                    self.receiveTillOK(buffer: newBuffer, completion: completion)
                }
            }
        }
    }

    // MARK: - 业务接口

    func syncStatus() {
        let cmd = SettingsModel.shared.tcpStatusCmd.trimmingCharacters(in: .whitespaces)
        sendCommand(cmd.isEmpty ? "status" : cmd) { [weak self] response in
            guard let self = self else { return }
            let lines = response.components(separatedBy: "\n")
            for line in lines {
                if line.hasPrefix("volume:") {
                    let parts = line.components(separatedBy: ":")
                    if parts.count >= 2, let vol = Int(parts[1].trimmingCharacters(in: .whitespaces)) {
                        DispatchQueue.main.async {
                            self.currentVolume = vol
                        }
                    }
                }
            }
        }
    }

    func increaseVolume(step: Int = 5, completion: @escaping (Int) -> Void) {
        let upStr = SettingsModel.shared.tcpVolUpCmd.trimmingCharacters(in: .whitespaces)
        if !upStr.isEmpty {
            sendCommand(upStr) { [weak self] _ in
                self?.syncStatus()
                DispatchQueue.main.async {
                    completion(-1)
                }
            }
            return
        }

        let currentPct = currentVolumePercentage
        let remainder = currentPct % step
        let basePct = remainder > (step / 2) ? currentPct + (step - remainder) : currentPct - remainder
        let targetPct = min(100, basePct + step)
        setVolumeByPercentage(targetPct, completion: completion)
    }

    func decreaseVolume(step: Int = 5, completion: @escaping (Int) -> Void) {
        let downStr = SettingsModel.shared.tcpVolDownCmd.trimmingCharacters(in: .whitespaces)
        if !downStr.isEmpty {
            sendCommand(downStr) { [weak self] _ in
                self?.syncStatus()
                DispatchQueue.main.async {
                    completion(-1)
                }
            }
            return
        }

        let currentPct = currentVolumePercentage
        let remainder = currentPct % step
        let basePct = remainder > (step / 2) ? currentPct + (step - remainder) : currentPct - remainder
        let targetPct = max(0, basePct - step)
        setVolumeByPercentage(targetPct, completion: completion)
    }

    func toggleMute(completion: @escaping (Int) -> Void) {
        let muteStr = SettingsModel.shared.tcpMuteCmd.trimmingCharacters(in: .whitespaces)
        if !muteStr.isEmpty {
            sendCommand(muteStr) { [weak self] _ in
                self?.syncStatus()
                DispatchQueue.main.async {
                    completion(-1)
                }
            }
            return
        }
        
        let currentPct = currentVolumePercentage
        if currentPct > 0 {
            preMuteVolumePct = currentPct
            setVolumeByPercentage(0) { _ in
                completion(0)
            }
        } else {
            let targetPct = preMuteVolumePct ?? 20
            setVolumeByPercentage(targetPct) { _ in
                completion(targetPct)
            }
        }
    }

    func setVolume(_ vol: Int, completion: @escaping (Int) -> Void) {
        let minVol = SettingsModel.shared.caryVolumeMin
        let maxVol = SettingsModel.shared.caryVolumeMax
        let clamped = min(maxVol, max(minVol, vol))
        var setCmd = SettingsModel.shared.tcpVolSetCmd.trimmingCharacters(in: .whitespaces)
        if setCmd.isEmpty { setCmd = "dmsvolume %d" }
        let finalCmd = setCmd.replacingOccurrences(of: "%d", with: "\(clamped)")

        sendCommand(finalCmd) { [weak self] _ in
            DispatchQueue.main.async {
                self?.currentVolume = clamped
                let range = max(1, maxVol - minVol)
                let pct = Int(round(Double(clamped - minVol) / Double(range) * 100))
                completion(pct)
            }
        }
    }

    /// 获取当前 Cary Audio 换算后的百分比音量 (0-100)
    var currentVolumePercentage: Int {
        let minVol = SettingsModel.shared.caryVolumeMin
        let maxVol = SettingsModel.shared.caryVolumeMax
        let range = max(1, maxVol - minVol)
        return max(0, min(100, Int(round(Double(currentVolume - minVol) / Double(range) * 100))))
    }

    /// 通过百分比音量 (0-100) 直接设置 Cary Audio 音量
    func setVolumeByPercentage(_ pct: Int, completion: ((Int) -> Void)? = nil) {
        let minVol = SettingsModel.shared.caryVolumeMin
        let maxVol = SettingsModel.shared.caryVolumeMax
        let clampedPct = max(0, min(100, pct))
        let range = Double(max(1, maxVol - minVol))
        let targetRaw = minVol + Int(round(range * Double(clampedPct) / 100.0))
        setVolume(targetRaw) { _ in
            DispatchQueue.main.async {
                completion?(clampedPct)
            }
        }
    }
}

