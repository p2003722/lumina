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
    
    func toggleMute(displayId: Int) {
        stateQueue.sync {
            ensureInitialized(displayId: displayId)
            let current = volumeCache[displayId] ?? 50
            
            if current > 0 {
                // 当前非静音，执行静音
                preMuteVolumeCache[displayId] = current
                volumeCache[displayId] = 0
                log.info("Volume mute: Display \(displayId) | \(current) → 0")
                immediateOrThrottledWrite(displayId: displayId, volume: 0)
            } else {
                // 当前已静音，恢复音量
                let target = preMuteVolumeCache[displayId] ?? 50
                // 如果之前也就是 0，为了能听见，恢复到 10
                let restoreTarget = target > 0 ? target : 10
                volumeCache[displayId] = restoreTarget
                log.info("Volume restore: Display \(displayId) | 0 → \(restoreTarget)")
                immediateOrThrottledWrite(displayId: displayId, volume: restoreTarget)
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
        // m1ddc 输出可能包含多行或不可见字符，例如：
        // "VCP control 62: current: 50, max: 100\n"
        let pattern = "current:\\s*(\\d+)"
        if let regex = try? NSRegularExpression(pattern: pattern, options: .caseInsensitive) {
            let nsRange = NSRange(output.startIndex..<output.endIndex, in: output)
            if let match = regex.firstMatch(in: output, options: [], range: nsRange) {
                if let range = Range(match.range(at: 1), in: output) {
                    return Int(output[range])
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

    private init() {}

    func connect(ip: String, completion: ((Bool) -> Void)? = nil) {
        guard !ip.isEmpty else { 
            completion?(false)
            return 
        }
        let host = NWEndpoint.Host(ip)
        let port = NWEndpoint.Port(integerLiteral: 6600)
        
        let parameters = NWParameters.tcp
        
        connection?.cancel()
        connection = NWConnection(host: host, port: port, using: parameters)
        
        connection?.stateUpdateHandler = { [weak self] state in
            guard let self = self else { return }
            switch state {
            case .ready:
                ShanghaiLogger.shared.info("Cary Audio Socket connected: \(ip)")
                self.isConnected = true
                self.receiveInitialHandshake()
                completion?(true)
            case .failed(let error):
                ShanghaiLogger.shared.error("Cary Audio 套接字连接失败: \(error)")
                self.isConnected = false
                self.connection?.cancel()
                completion?(false)
            case .waiting(let error):
                ShanghaiLogger.shared.error("Cary Audio 套接字连接等待中/超时: \(error)")
                self.isConnected = false
                self.connection?.cancel()
                completion?(false)
            case .cancelled:
                self.isConnected = false
                completion?(false)
            default:
                break
            }
        }
        
        connection?.start(queue: queue)
    }

    func disconnect() {
        connection?.cancel()
        connection = nil
        isConnected = false
    }

    private func receiveInitialHandshake() {
        // TCP 建立时 Cary 会主动发 "OK MPD 0.35\n" 或类似响应
        connection?.receive(minimumIncompleteLength: 1, maximumLength: 1024) { [weak self] data, _, _, _ in
            if let data = data, let line = String(data: data, encoding: .utf8) {
                ShanghaiLogger.shared.info("Cary handshake: \(line.trimmingCharacters(in: .newlines))")
            }
            ShanghaiLogger.shared.info("Triggering system sync...")
            self?.syncStatus()
        }
    }

    // 核心发送机
    func sendCommand(_ command: String, completion: ((String) -> Void)? = nil) {
        let payload = command + "\n"
        guard let data = payload.data(using: .utf8), isConnected else { return }

        connection?.send(content: data, completion: .contentProcessed { error in
            if let error = error {
                ShanghaiLogger.shared.error("Cary Cmd (\(command)) 发送失败：\(error)")
                return
            }
            if let completion = completion {
                self.receiveTillOK(buffer: "", completion: completion)
            }
        })
    }

    // 循环接收直到碰到 OK\n 或 ACK\n
    private func receiveTillOK(buffer: String, completion: @escaping (String) -> Void) {
        connection?.receive(minimumIncompleteLength: 1, maximumLength: 4096) { [weak self] data, _, isComplete, _ in
            guard let self = self, let data = data, let str = String(data: data, encoding: .utf8) else { return }
            let newBuffer = buffer + str
            if newBuffer.contains("OK\n") || newBuffer.contains("ACK") {
                completion(newBuffer)
            } else {
                self.receiveTillOK(buffer: newBuffer, completion: completion)
            }
        }
    }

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
                            // ShanghaiLogger.shared.info("已拉取 Cary 音量: \(vol)")
                        }
                    }
                }
            }
        }
    }

    func increaseVolume(step: Int = 1, completion: @escaping (Int) -> Void) {
        let upStr = SettingsModel.shared.tcpVolUpCmd.trimmingCharacters(in: .whitespaces)
        if !upStr.isEmpty {
            sendCommand(upStr) { [weak self] _ in
                self?.syncStatus()
                DispatchQueue.main.async {
                    completion(-1) // Signal caller to use latest synced volume
                }
            }
            return
        }
        let minVol = SettingsModel.shared.caryVolumeMin
        let maxVol = SettingsModel.shared.caryVolumeMax
        let range = Double(max(1, maxVol - minVol))
        let exactStep = Int(round(range * Double(step) / 100.0))
        let val = currentVolume + max(1, exactStep)
        setVolume(val, completion: completion)
    }

    func decreaseVolume(step: Int = 1, completion: @escaping (Int) -> Void) {
        let downStr = SettingsModel.shared.tcpVolDownCmd.trimmingCharacters(in: .whitespaces)
        if !downStr.isEmpty {
            sendCommand(downStr) { [weak self] _ in
                self?.syncStatus()
                DispatchQueue.main.async {
                    completion(-1) // Signal caller to use latest synced volume
                }
            }
            return
        }
        let minVol = SettingsModel.shared.caryVolumeMin
        let maxVol = SettingsModel.shared.caryVolumeMax
        let range = Double(max(1, maxVol - minVol))
        let exactStep = Int(round(range * Double(step) / 100.0))
        let val = currentVolume - max(1, exactStep)
        setVolume(val, completion: completion)
    }

    func toggleMute(completion: @escaping (Int) -> Void) {
        let muteStr = SettingsModel.shared.tcpMuteCmd.trimmingCharacters(in: .whitespaces)
        if !muteStr.isEmpty {
            sendCommand(muteStr) { [weak self] _ in
                self?.syncStatus()
                DispatchQueue.main.async {
                    completion(-1) // Signal caller to use latest synced state, or just wait for HUD
                }
            }
            return
        }
        
        let minVol = SettingsModel.shared.caryVolumeMin
        let maxVol = SettingsModel.shared.caryVolumeMax
        let range = max(1, maxVol - minVol)
        let pct = Int(round(Double(currentVolume - minVol) / Double(range) * 100))
        completion(pct)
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
}
