//
//  InputSourceController.swift
//  DisplayToolbox
//
//  核心职责：通过 m1ddc 切换外接显示器的输入源（如 USB-C ↔ HDMI）。
//  使用 DDC/CI VCP Code 0x60 (Input Select) 发送切换指令。
//
//

import Foundation

class InputSourceController {

    // MARK: - 动态配置（从 SettingsModel 读取）

    /// 输入源的 VCP Code 值列表（从设置中动态读取）
    private var inputSources: [Int] {
        [SettingsModel.shared.inputSourceA, SettingsModel.shared.inputSourceB]
    }

    /// 输入源名称映射
    private var inputSourceNames: [Int: String] {
        [
            SettingsModel.shared.inputSourceA: SettingsModel.shared.inputSourceAName,
            SettingsModel.shared.inputSourceB: SettingsModel.shared.inputSourceBName,
        ]
    }

    /// 每个显示器当前选中的输入源索引
    private var currentInputIndex: [Int: Int] = [:]

    /// m1ddc 命令行工具的绝对路径
    private var m1ddcPath: String { SettingsModel.shared.m1ddcPath }

    /// 输入源 VCP 参数名（默认 "input"，即 VCP 0x60）
    private var inputVcpParam: String { SettingsModel.shared.inputVcpParam }

    /// 上海时区日志器
    private let log = ShanghaiLogger.shared

    /// 切换冷却时间（从设置中动态读取）
    private var cooldownInterval: TimeInterval {
        Double(SettingsModel.shared.inputSwitchCooldown) / 1000.0
    }

    /// 上次切换时间戳
    private var lastSwitchTime: [Int: Date] = [:]

    // MARK: - 公开接口

    /// 切换指定显示器的输入源（循环切换）。
    ///
    /// 切换逻辑：
    /// 1. 获取当前输入源在 inputSources 数组中的索引
    /// 2. 索引 +1 后取模，得到下一个输入源
    /// 3. 调用 m1ddc 发送 VCP Code 0x60 指令
    ///
    /// - Parameter displayId: 显示器索引（1-based）
    func switchInput(displayId: Int) {
        // 冷却时间检查：防止 1 秒内连续切换
        let now = Date()
        if let lastTime = lastSwitchTime[displayId],
           now.timeIntervalSince(lastTime) < cooldownInterval {
            log.info("Input switch cooldown active（\(cooldownInterval)s 内不可重复切换），忽略本次请求。")
            return
        }
        lastSwitchTime[displayId] = now

        // 计算下一个输入源
        let currentIndex = currentInputIndex[displayId] ?? 0
        let nextIndex = (currentIndex + 1) % inputSources.count
        let targetVcpValue = inputSources[nextIndex]
        let targetName = inputSourceNames[targetVcpValue] ?? "Unknown(\(targetVcpValue))"

        currentInputIndex[displayId] = nextIndex

        log.info("Switch input: Display \(displayId) → \(targetName) (VCP=\(targetVcpValue))")

        executeM1ddcSetInput(displayId: displayId, vcpValue: targetVcpValue)
    }

    // MARK: - m1ddc 底层调用

    /// 通过 m1ddc 设置显示器输入源。
    ///
    /// 命令格式: `m1ddc display <id> set input <vcpValue>`
    ///
    /// - Parameters:
    ///   - displayId: 显示器索引（1-based）
    ///   - vcpValue: DDC/CI VCP Code 0x60 的目标值
    private func executeM1ddcSetInput(displayId: Int, vcpValue: Int) {
        let arguments = ["display", "\(displayId)", "set", inputVcpParam, "\(vcpValue)"]

        log.info("m1ddc input switch: \(m1ddcPath) \(arguments.joined(separator: " "))")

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
                    self.log.info("Input switch success: Display \(displayId) → VCP \(vcpValue)")
                } else {
                    self.log.error("m1ddc 输入源切换失败，退出码: \(exitCode)")
                }
            } catch {
                self.log.error("m1ddc 执行异常: \(error.localizedDescription)")
            }
        }
    }
}
