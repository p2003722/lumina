//
//  ShanghaiLogger.swift
//  DisplayToolbox
//
//  核心职责：全局日志工具，所有时间戳强制使用上海（东八区）时间。
//  格式：[yyyy-MM-dd HH:mm:ss] LEVEL message
//

import Foundation

/// 上海时区日志器（单例模式）
///
/// 所有日志输出均使用 Asia/Shanghai 时区的格式化时间戳，
/// 确保在任何系统时区设置下日志的时间都是一致的东八区时间。
class ShanghaiLogger {

    // MARK: - 单例

    static let shared = ShanghaiLogger()

    // MARK: - 内部属性

    /// 预配置的日期格式化器（线程安全，DateFormatter 自身是线程安全的）
    /// 时区锁定为 Asia/Shanghai，格式为 yyyy-MM-dd HH:mm:ss
    private let dateFormatter: DateFormatter = {
        let formatter = DateFormatter()
        formatter.dateFormat = "yyyy-MM-dd HH:mm:ss"
        formatter.timeZone = TimeZone(identifier: "Asia/Shanghai")
        formatter.locale = Locale(identifier: "zh_CN")
        return formatter
    }()

    // MARK: - 初始化

    private init() {}

    // MARK: - 日志方法

    /// 信息级别日志
    func info(_ message: String) {
        print("[\(currentTimestamp())] [INFO] \(message)")
    }

    /// 调试级别日志
    func debug(_ message: String) {
        #if DEBUG
        print("[\(currentTimestamp())] 🐛 [DEBUG] \(message)")
        #endif
    }

    /// 错误级别日志
    func error(_ message: String) {
        print("[\(currentTimestamp())] [ERROR] \(message)")
    }

    // MARK: - 时间戳生成

    /// 获取当前上海时区的格式化时间戳
    ///
    /// - Returns: 格式为 "yyyy-MM-dd HH:mm:ss" 的上海时间字符串
    func currentTimestamp() -> String {
        return dateFormatter.string(from: Date())
    }
}
