//
//  SettingsWindowController.swift
//  DisplayToolbox
//
//  核心职责：管理应用的设置主窗口（独立 NSWindow），提供用户可配置的选项界面。
//  窗口风格：macOS 原生设置窗口风格，带标题栏和工具栏。
//

import Cocoa
import SwiftUI
import ServiceManagement

class SettingsWindowController {

    // MARK: - 属性

    private var window: NSWindow?
    private let settingsModel = SettingsModel.shared
    private let log = ShanghaiLogger.shared

    // MARK: - 公开方法

    func showWindow() {
        if let existingWindow = window, existingWindow.isVisible {
            existingWindow.makeKeyAndOrderFront(nil)
            NSApp.activate(ignoringOtherApps: true)
            return
        }

        let settingsView = SettingsView(model: settingsModel)
        let hostingController = NSHostingController(rootView: settingsView)

        let newWindow = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 600, height: 540),
            styleMask: [.titled, .closable, .miniaturizable, .fullSizeContentView],
            backing: .buffered,
            defer: false
        )

        newWindow.title = "Lumina - 原生外设引擎"
        newWindow.contentViewController = hostingController
        newWindow.center()
        newWindow.isReleasedWhenClosed = false
        newWindow.titlebarAppearsTransparent = true
        newWindow.titleVisibility = .hidden
        newWindow.appearance = NSAppearance(named: .darkAqua)
        newWindow.isMovableByWindowBackground = true
        newWindow.level = .normal

        self.window = newWindow

        newWindow.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)

        log.info("Settings window opened.")
    }
}

// MARK: - 设置数据模型（持久化）

class SettingsModel: ObservableObject {

    static let shared = SettingsModel()

    // ── 工具路径 ──
    @Published var m1ddcPath: String {
        didSet { UserDefaults.standard.set(m1ddcPath, forKey: "m1ddcPath") }
    }

    // ── 亮度控制 ──
    @Published var brightnessStep: Int {
        didSet { UserDefaults.standard.set(brightnessStep, forKey: "brightnessStep") }
    }
    
    @Published var volumeStep: Int {
        didSet { UserDefaults.standard.set(volumeStep, forKey: "volumeStep") }
    }

    @Published var brightnessMin: Int {
        didSet { UserDefaults.standard.set(brightnessMin, forKey: "brightnessMin") }
    }

    @Published var brightnessMax: Int {
        didSet { UserDefaults.standard.set(brightnessMax, forKey: "brightnessMax") }
    }

    // ── 输入源 ──
    @Published var inputSourceA: Int {
        didSet { UserDefaults.standard.set(inputSourceA, forKey: "inputSourceA") }
    }

    @Published var inputSourceAName: String {
        didSet { UserDefaults.standard.set(inputSourceAName, forKey: "inputSourceAName") }
    }

    @Published var inputSourceB: Int {
        didSet { UserDefaults.standard.set(inputSourceB, forKey: "inputSourceB") }
    }

    @Published var inputSourceBName: String {
        didSet { UserDefaults.standard.set(inputSourceBName, forKey: "inputSourceBName") }
    }

    // ── HUD ──
    @Published var showBrightnessHud: Bool {
        didSet { UserDefaults.standard.set(showBrightnessHud, forKey: "showBrightnessHud") }
    }

    @Published var hudDuration: Double {
        didSet { UserDefaults.standard.set(hudDuration, forKey: "hudDuration") }
    }

    @Published var hudPosition: HudPosition {
        didSet { UserDefaults.standard.set(hudPosition.rawValue, forKey: "hudPosition") }
    }

    @Published var hudStyle: HudStyle {
        didSet { UserDefaults.standard.set(hudStyle.rawValue, forKey: "hudStyle") }
    }

    // ── 按键拦截开关 ──
    @Published var interceptF1F2: Bool {
        didSet { UserDefaults.standard.set(interceptF1F2, forKey: "interceptF1F2") }
    }

    @Published var interceptF4: Bool {
        didSet { UserDefaults.standard.set(interceptF4, forKey: "interceptF4") }
    }

    @Published var interceptVolume: Bool {
        didSet { UserDefaults.standard.set(interceptVolume, forKey: "interceptVolume") }
    }
    
    // 0: 仅外接显示器(DDC), 1: 仅系统自带硬件, 2: 双屏联动同步
    @Published var brightnessControlTarget: Int {
        didSet { UserDefaults.standard.set(brightnessControlTarget, forKey: "brightnessControlTarget") }
    }

    /// 是否开启多屏/双屏同步亮度调节
    @Published var syncAllDisplaysBrightness: Bool {
        didSet { UserDefaults.standard.set(syncAllDisplaysBrightness, forKey: "syncAllDisplaysBrightness") }
    }

    /// 是否开启自动检测系统音频输出并切换音量控制目标
    @Published var autoDetectAudioOutput: Bool {
        didSet {
            UserDefaults.standard.set(autoDetectAudioOutput, forKey: "autoDetectAudioOutput")
            if autoDetectAudioOutput {
                AudioOutputManager.shared.refreshNow()
            }
        }
    }

    /// 绑定 Cary Audio 的音频输出设备名称（留空则自动匹配 Cary / AiOS / SMSL）
    @Published var caryAudioOutputDeviceName: String {
        didSet {
            UserDefaults.standard.set(caryAudioOutputDeviceName, forKey: "caryAudioOutputDeviceName")
            if autoDetectAudioOutput {
                AudioOutputManager.shared.refreshNow()
            }
        }
    }
    
    @Published var volumeControlTarget: Int {
        didSet { 
            UserDefaults.standard.set(volumeControlTarget, forKey: "volumeControlTarget") 
            if volumeControlTarget == 3 {
                CaryAudioController.shared.connect(ip: caryAudioIP)
            } else {
                CaryAudioController.shared.disconnect()
            }
        }
    }

    @Published var caryAudioIP: String {
        didSet { 
            UserDefaults.standard.set(caryAudioIP, forKey: "caryAudioIP") 
            if volumeControlTarget == 3 {
                CaryAudioController.shared.connect(ip: caryAudioIP)
            }
        }
    }

    @Published var caryVolumeMin: Int {
        didSet { UserDefaults.standard.set(caryVolumeMin, forKey: "caryVolumeMin") }
    }

    @Published var caryVolumeMax: Int {
        didSet { UserDefaults.standard.set(caryVolumeMax, forKey: "caryVolumeMax") }
    }

    // ── 自定义按键绑定（NX_KEYTYPE 值）──
    @Published var keyBrightnessUp: Int {
        didSet { UserDefaults.standard.set(keyBrightnessUp, forKey: "keyBrightnessUp") }
    }

    @Published var keyBrightnessDown: Int {
        didSet { UserDefaults.standard.set(keyBrightnessDown, forKey: "keyBrightnessDown") }
    }

    @Published var keyInputSwitch: Int {
        didSet { UserDefaults.standard.set(keyInputSwitch, forKey: "keyInputSwitch") }
    }

    @Published var keyVolumeUp: Int {
        didSet { UserDefaults.standard.set(keyVolumeUp, forKey: "keyVolumeUp") }
    }

    @Published var keyVolumeDown: Int {
        didSet { UserDefaults.standard.set(keyVolumeDown, forKey: "keyVolumeDown") }
    }

    @Published var keyVolumeMute: Int {
        didSet { UserDefaults.standard.set(keyVolumeMute, forKey: "keyVolumeMute") }
    }

    // ── 键盘扫描码绑定（Keychron 等第三方键盘）──
    @Published var scanBrightnessUp: Int {
        didSet { UserDefaults.standard.set(scanBrightnessUp, forKey: "scanBrightnessUp") }
    }

    @Published var scanBrightnessDown: Int {
        didSet { UserDefaults.standard.set(scanBrightnessDown, forKey: "scanBrightnessDown") }
    }

    @Published var scanInputSwitch: Int {
        didSet { UserDefaults.standard.set(scanInputSwitch, forKey: "scanInputSwitch") }
    }

    @Published var scanVolumeUp: Int {
        didSet { UserDefaults.standard.set(scanVolumeUp, forKey: "scanVolumeUp") }
    }

    @Published var scanVolumeDown: Int {
        didSet { UserDefaults.standard.set(scanVolumeDown, forKey: "scanVolumeDown") }
    }

    @Published var scanVolumeMute: Int {
        didSet { UserDefaults.standard.set(scanVolumeMute, forKey: "scanVolumeMute") }
    }

    // ── 按键录制状态（录制时 CGEventTap 放行所有事件）──
    @Published var isRecordingKey: Bool = false

    // ── DDC/CI 信号自定义 ──
    @Published var brightnessVcpParam: String {
        didSet { UserDefaults.standard.set(brightnessVcpParam, forKey: "brightnessVcpParam") }
    }

    @Published var inputVcpParam: String {
        didSet { UserDefaults.standard.set(inputVcpParam, forKey: "inputVcpParam") }
    }

    // ── TCP 音量控制信号 (Cary Audio) ──
    @Published var tcpStatusCmd: String {
        didSet { UserDefaults.standard.set(tcpStatusCmd, forKey: "tcpStatusCmd") }
    }
    @Published var tcpVolUpCmd: String {
        didSet { UserDefaults.standard.set(tcpVolUpCmd, forKey: "tcpVolUpCmd") }
    }
    @Published var tcpVolDownCmd: String {
        didSet { UserDefaults.standard.set(tcpVolDownCmd, forKey: "tcpVolDownCmd") }
    }
    @Published var tcpVolSetCmd: String {
        didSet { UserDefaults.standard.set(tcpVolSetCmd, forKey: "tcpVolSetCmd") }
    }
    @Published var tcpMuteCmd: String {
        didSet { UserDefaults.standard.set(tcpMuteCmd, forKey: "tcpMuteCmd") }
    }

    // ── 通用 ──
    @Published var launchAtLogin: Bool {
        didSet {
            UserDefaults.standard.set(launchAtLogin, forKey: "launchAtLogin")
            updateLoginItem()
        }
    }

    @Published var showMenuBarIcon: Bool {
        didSet { UserDefaults.standard.set(showMenuBarIcon, forKey: "showMenuBarIcon") }
    }

    @Published var debugMode: Bool {
        didSet { UserDefaults.standard.set(debugMode, forKey: "debugMode") }
    }

    // ── 防抖 ──
    @Published var throttleDelay: Int {
        didSet { UserDefaults.standard.set(throttleDelay, forKey: "throttleDelay") }
    }

    /// 输入源切换冷却时间（毫秒）
    @Published var inputSwitchCooldown: Int {
        didSet { UserDefaults.standard.set(inputSwitchCooldown, forKey: "inputSwitchCooldown") }
    }

    /// 自动探测系统中可用的 m1ddc 命令行工具路径
    static func autoDetectM1ddcPath() -> String {
        let candidates = [
            "/opt/homebrew/bin/m1ddc",
            "\(NSHomeDirectory())/.homebrew/bin/m1ddc",
            "/usr/local/bin/m1ddc",
            "/usr/bin/m1ddc"
        ]
        for path in candidates {
            if FileManager.default.isExecutableFile(atPath: path) {
                return path
            }
        }

        // 尝试通过 which 命令查找
        let pipe = Pipe()
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/bin/which")
        process.arguments = ["m1ddc"]
        process.standardOutput = pipe
        if let _ = try? process.run() {
            process.waitUntilExit()
            let data = pipe.fileHandleForReading.readDataToEndOfFile()
            if let output = String(data: data, encoding: .utf8)?.trimmingCharacters(in: .whitespacesAndNewlines), !output.isEmpty, FileManager.default.isExecutableFile(atPath: output) {
                return output
            }
        }
        return "/opt/homebrew/bin/m1ddc"
    }

    private init() {
        let defaults = UserDefaults.standard

        // 工具路径：优先使用有效配置，若不存在则自动探测系统中可用路径
        if let savedPath = defaults.string(forKey: "m1ddcPath"), FileManager.default.isExecutableFile(atPath: savedPath) {
            self.m1ddcPath = savedPath
        } else {
            self.m1ddcPath = SettingsModel.autoDetectM1ddcPath()
        }

        // 设置范围与步长
        self.brightnessStep = defaults.integer(forKey: "brightnessStep") == 0 ? 5 : defaults.integer(forKey: "brightnessStep")
        let rawVolStep = defaults.integer(forKey: "volumeStep")
        self.volumeStep = (rawVolStep == 0 || ![1, 2, 5, 10, 20].contains(rawVolStep)) ? 5 : rawVolStep
        
        self.brightnessMin = defaults.object(forKey: "brightnessMin") == nil ? 0 : defaults.integer(forKey: "brightnessMin")
        self.brightnessMax = defaults.object(forKey: "brightnessMax") == nil ? 100 : defaults.integer(forKey: "brightnessMax")

        // 输入源
        self.inputSourceA = defaults.integer(forKey: "inputSourceA") == 0 ? 27 : defaults.integer(forKey: "inputSourceA")
        self.inputSourceAName = defaults.string(forKey: "inputSourceAName") ?? "USB-C"
        self.inputSourceB = defaults.integer(forKey: "inputSourceB") == 0 ? 17 : defaults.integer(forKey: "inputSourceB")
        self.inputSourceBName = defaults.string(forKey: "inputSourceBName") ?? "HDMI"

        // HUD
        self.showBrightnessHud = defaults.object(forKey: "showBrightnessHud") == nil ? true : defaults.bool(forKey: "showBrightnessHud")
        self.hudDuration = defaults.double(forKey: "hudDuration") == 0 ? 1.2 : defaults.double(forKey: "hudDuration")
        self.hudPosition = HudPosition(rawValue: defaults.string(forKey: "hudPosition") ?? "") ?? .bottomCenter
        self.hudStyle = HudStyle(rawValue: defaults.string(forKey: "hudStyle") ?? "") ?? .compact

        // 按键拦截
        self.interceptF1F2 = defaults.object(forKey: "interceptF1F2") == nil ? true : defaults.bool(forKey: "interceptF1F2")
        self.interceptF4 = defaults.object(forKey: "interceptF4") == nil ? true : defaults.bool(forKey: "interceptF4")
        self.interceptVolume = defaults.object(forKey: "interceptVolume") == nil ? true : defaults.bool(forKey: "interceptVolume")
        
        // 控制目标
        self.brightnessControlTarget = defaults.integer(forKey: "brightnessControlTarget")
        self.syncAllDisplaysBrightness = defaults.bool(forKey: "syncAllDisplaysBrightness")
        self.autoDetectAudioOutput = defaults.object(forKey: "autoDetectAudioOutput") == nil ? true : defaults.bool(forKey: "autoDetectAudioOutput")
        self.caryAudioOutputDeviceName = defaults.string(forKey: "caryAudioOutputDeviceName") ?? ""
        self.volumeControlTarget = defaults.integer(forKey: "volumeControlTarget")
        self.caryAudioIP = defaults.string(forKey: "caryAudioIP") ?? ""
        self.caryVolumeMin = defaults.object(forKey: "caryVolumeMin") == nil ? 0 : defaults.integer(forKey: "caryVolumeMin")
        self.caryVolumeMax = defaults.object(forKey: "caryVolumeMax") == nil ? 40 : defaults.integer(forKey: "caryVolumeMax")

        // 自定义按键绑定
        self.keyBrightnessUp = defaults.object(forKey: "keyBrightnessUp") == nil ? 2 : defaults.integer(forKey: "keyBrightnessUp")
        self.keyBrightnessDown = defaults.object(forKey: "keyBrightnessDown") == nil ? 3 : defaults.integer(forKey: "keyBrightnessDown")
        let savedInputSwitch = defaults.object(forKey: "keyInputSwitch") as? Int
        self.keyInputSwitch = (savedInputSwitch == nil || savedInputSwitch == 16) ? -1 : savedInputSwitch!
        self.keyVolumeUp = defaults.object(forKey: "keyVolumeUp") == nil ? 0 : defaults.integer(forKey: "keyVolumeUp")
        self.keyVolumeDown = defaults.object(forKey: "keyVolumeDown") == nil ? 1 : defaults.integer(forKey: "keyVolumeDown")
        self.keyVolumeMute = defaults.object(forKey: "keyVolumeMute") == nil ? 7 : defaults.integer(forKey: "keyVolumeMute")

        // 键盘扫描码绑定（Keychron 等）
        self.scanBrightnessUp = defaults.object(forKey: "scanBrightnessUp") == nil ? 145 : defaults.integer(forKey: "scanBrightnessUp")
        self.scanBrightnessDown = defaults.object(forKey: "scanBrightnessDown") == nil ? 144 : defaults.integer(forKey: "scanBrightnessDown")
        self.scanInputSwitch = defaults.object(forKey: "scanInputSwitch") == nil ? 131 : defaults.integer(forKey: "scanInputSwitch")
        self.scanVolumeUp = defaults.object(forKey: "scanVolumeUp") == nil ? 111 : defaults.integer(forKey: "scanVolumeUp")
        self.scanVolumeDown = defaults.object(forKey: "scanVolumeDown") == nil ? 103 : defaults.integer(forKey: "scanVolumeDown")
        self.scanVolumeMute = defaults.object(forKey: "scanVolumeMute") == nil ? 109 : defaults.integer(forKey: "scanVolumeMute")

        // DDC/CI 信号
        self.brightnessVcpParam = defaults.string(forKey: "brightnessVcpParam") ?? "luminance"
        self.inputVcpParam = defaults.string(forKey: "inputVcpParam") ?? "input"

        // TCP 音量信号
        self.tcpStatusCmd = defaults.string(forKey: "tcpStatusCmd") ?? "status"
        self.tcpVolUpCmd = defaults.string(forKey: "tcpVolUpCmd") ?? ""
        self.tcpVolDownCmd = defaults.string(forKey: "tcpVolDownCmd") ?? ""
        self.tcpMuteCmd = defaults.string(forKey: "tcpMuteCmd") ?? ""
        self.tcpVolSetCmd = defaults.string(forKey: "tcpVolSetCmd") ?? "dmsvolume %d"

        // 通用
        self.launchAtLogin = defaults.bool(forKey: "launchAtLogin")
        self.showMenuBarIcon = defaults.object(forKey: "showMenuBarIcon") == nil ? true : defaults.bool(forKey: "showMenuBarIcon")
        self.debugMode = defaults.bool(forKey: "debugMode")

        // 防抖
        self.throttleDelay = defaults.integer(forKey: "throttleDelay") == 0 ? 150 : defaults.integer(forKey: "throttleDelay")
        self.inputSwitchCooldown = defaults.integer(forKey: "inputSwitchCooldown") == 0 ? 1000 : defaults.integer(forKey: "inputSwitchCooldown")
    }

    /// 更新登录项状态
    private func updateLoginItem() {
        do {
            if launchAtLogin {
                try SMAppService.mainApp.register()
            } else {
                try SMAppService.mainApp.unregister()
            }
        } catch {
            print("登录项更新失败: \(error)")
        }
    }

    /// 重置所有设置为默认值
    func resetToDefaults() {
        m1ddcPath = SettingsModel.autoDetectM1ddcPath()
        brightnessStep = 5
        volumeStep = 5
        brightnessMin = 0
        brightnessMax = 100
        inputSourceA = 27
        inputSourceAName = "USB-C"
        inputSourceB = 17
        inputSourceBName = "HDMI"
        showBrightnessHud = true
        hudDuration = 1.2
        hudPosition = .bottomCenter
        hudStyle = .compact
        interceptF1F2 = true
        interceptF4 = true
        interceptVolume = true
        
        brightnessControlTarget = 0
        syncAllDisplaysBrightness = false
        autoDetectAudioOutput = true
        caryAudioOutputDeviceName = ""
        volumeControlTarget = 0
        
        keyBrightnessUp = 2
        keyBrightnessDown = 3
        keyInputSwitch = 16
        keyVolumeUp = 0
        keyVolumeDown = 1
        keyVolumeMute = 7

        scanBrightnessUp = 145
        scanBrightnessDown = 144
        scanInputSwitch = 131
        scanVolumeUp = 111
        scanVolumeDown = 103
        scanVolumeMute = 109
        
        brightnessVcpParam = "luminance"
        inputVcpParam = "input"
        launchAtLogin = false
        showMenuBarIcon = true
        debugMode = false
        throttleDelay = 150
        inputSwitchCooldown = 1000
    }
}

// MARK: - NX_KEYTYPE 媒体键选项（供 UI Picker 使用）

/// 使用 struct 而非 enum，因为 NX_KEYTYPE 值存在重叠（如 16 同时是 Launchpad 和 Play）
struct NxMediaKeyOption: Identifiable, Hashable {
    let code: Int
    let name: String

    var id: Int { code }

    /// Picker 中显示的格式化名称
    var displayName: String {
        "\(name) (\(code))"
    }

    /// 常用媒体键列表（用于 Picker 选项）
    static let commonKeys: [NxMediaKeyOption] = [
        .init(code: 0,   name: "Sound Up"),
        .init(code: 1,   name: "Sound Down"),
        .init(code: 2,   name: "Brightness Up — F2"),
        .init(code: 3,   name: "Brightness Down — F1"),
        .init(code: 7,   name: "Mute"),
        .init(code: 11,  name: "Contrast Up"),
        .init(code: 12,  name: "Contrast Down"),
        .init(code: 14,  name: "Eject"),
        .init(code: 16,  name: "Launchpad — F4"),
        .init(code: 17,  name: "Next Track"),
        .init(code: 18,  name: "Previous Track"),
        .init(code: 20,  name: "Rewind"),
        .init(code: 21,  name: "KB Backlight Up"),
        .init(code: 22,  name: "KB Backlight Down"),
        .init(code: 131, name: "Launchpad Alt"),
    ]
}

// MARK: - DDC/CI VCP 参数选项（供 Picker 使用）

struct VcpParamOption: Identifiable, Hashable {
    let param: String
    let name: String
    let vcpHex: String

    var id: String { param }
    var displayName: String { "\(name) (\(vcpHex))" }

    static let brightnessOptions: [VcpParamOption] = [
        .init(param: "luminance",   name: "亮度 Luminance",     vcpHex: "VCP 0x10"),
        .init(param: "contrast",    name: "对比度 Contrast",     vcpHex: "VCP 0x12"),
        .init(param: "volume",      name: "音量 Volume",         vcpHex: "VCP 0x62"),
        .init(param: "0x10",        name: "原始 0x10",           vcpHex: "VCP 0x10"),
        .init(param: "0x12",        name: "原始 0x12",           vcpHex: "VCP 0x12"),
    ]

    static let inputOptions: [VcpParamOption] = [
        .init(param: "input",  name: "输入源 Input Select", vcpHex: "VCP 0x60"),
        .init(param: "0x60",   name: "原始 0x60",           vcpHex: "VCP 0x60"),
    ]
}

// MARK: - HUD 位置枚举

enum HudPosition: String, CaseIterable, Identifiable {
    case topCenter = "top_center"
    case center = "center"
    case bottomCenter = "bottom_center"

    var id: String { rawValue }

    var displayName: String {
        switch self {
        case .topCenter: return "顶部居中"
        case .center: return "屏幕中央"
        case .bottomCenter: return "底部居中"
        }
    }

    var icon: String {
        switch self {
        case .topCenter: return "arrow.up.to.line"
        case .center: return "circle.circle"
        case .bottomCenter: return "arrow.down.to.line"
        }
    }
}

// MARK: - Bundle 版本号扩展

extension Bundle {
    /// 返回 `version (build <hash>)` 格式的完整版本号（例如 "1.1.0 (build aef63c2)"）
    var fullVersionString: String {
        let version = infoDictionary?["CFBundleShortVersionString"] as? String ?? "1.0.0"
        let gitHash = infoDictionary?["GitCommitHash"] as? String
        let bundleVersion = infoDictionary?["CFBundleVersion"] as? String ?? "1"
        let buildTag = (gitHash != nil && !gitHash!.isEmpty && gitHash != "dev") ? gitHash! : bundleVersion
        return "\(version) (build \(buildTag))"
    }
}

// MARK: - SwiftUI 设置视图

struct SettingsView: View {

    @ObservedObject var model: SettingsModel
    @ObservedObject private var audioManager = AudioOutputManager.shared

    @State private var selectedTab: SettingsTab = .general
    @State private var showResetConfirm = false
    @State private var testConnStatus: String? = nil

    var body: some View {
        VStack(spacing: 0) {
            // 给系统红绿灯留出安全距
            HStack { Spacer() }
                .frame(height: 12)

            tabBar
                .padding(.bottom, 12)

            Group {
                switch selectedTab {
                case .general:
                    generalTab
                case .display:
                    displayTab
                case .audio:
                    audioTab
                case .keys:
                    keysTab
                case .about:
                    aboutTab
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
        }
        .frame(width: 600, height: 540)
        // 恢复清爽深色的纯净 macOS 材质
        .background(Color(nsColor: .windowBackgroundColor))
        .preferredColorScheme(.dark)
    }

    // MARK: - 标签栏

    private var tabBar: some View {
        HStack(spacing: 6) {
            tabButton(tab: .general, icon: "gearshape.fill", label: "通用")
            tabButton(tab: .display, icon: "display", label: "显示")
            tabButton(tab: .audio, icon: "speaker.wave.2.fill", label: "声音")
            tabButton(tab: .keys, icon: "keyboard.fill", label: "按键")
            tabButton(tab: .about, icon: "info.circle.fill", label: "关于")
        }
        .padding(.horizontal, 8)
        .padding(.vertical, 8)
        .background(
            Capsule()
                .fill(Color.black.opacity(0.35))
                .background(.ultraThinMaterial)
                .clipShape(Capsule())
                .overlay(
                    Capsule()
                        .strokeBorder(LinearGradient(
                            colors: [Color.white.opacity(0.4), Color.clear, Color.white.opacity(0.1)],
                            startPoint: .topLeading, endPoint: .bottomTrailing
                        ), lineWidth: 1)
                )
        )
        .padding(.horizontal, 16)
    }

    @Namespace private var tabAnimation

    private func tabButton(tab: SettingsTab, icon: String, label: String) -> some View {
        let isSelected = selectedTab == tab
        return Button(action: {
            withAnimation(.spring(response: 0.35, dampingFraction: 0.75)) {
                selectedTab = tab
            }
        }) {
            HStack(spacing: 6) {
                Image(systemName: icon)
                    .font(.system(size: 13, weight: .semibold))
                Text(label)
                    .font(.system(size: 13, weight: .medium))
            }
            .foregroundColor(isSelected ? .white : .secondary)
            .padding(.horizontal, 16)
            .padding(.vertical, 8)
            .background(
                ZStack {
                    if isSelected {
                        Capsule()
                            .fill(Color.white.opacity(0.2))
                            .matchedGeometryEffect(id: "tab_bg", in: tabAnimation)
                    }
                }
            )
            .contentShape(Capsule())
        }
        .buttonStyle(.plain)
        .focusable(false)
    }

    // MARK: - 通用设置

    private var generalTab: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 24) {
                // 启动与行为
                settingsSection(title: "启动与行为") {
                    VStack(alignment: .leading, spacing: 10) {
                        settingsToggle(label: "开机自动启动", isOn: $model.launchAtLogin)
                        settingsToggle(label: "在状态栏显示图标", isOn: $model.showMenuBarIcon)
                        settingsToggle(label: "调试日志（控制台输出详细信息）", isOn: $model.debugMode)
                    }
                }

                // 命令行工具
                settingsSection(title: "命令行工具") {
                    VStack(alignment: .leading, spacing: 8) {
                        Text("m1ddc 路径")
                            .font(.system(size: 12, weight: .medium))
                            .foregroundColor(.secondary)

                        HStack {
                            TextField("m1ddc 路径", text: $model.m1ddcPath)
                                .textFieldStyle(.roundedBorder)
                                .font(.system(size: 12, design: .monospaced))

                            Button("自动检测") {
                                model.m1ddcPath = SettingsModel.autoDetectM1ddcPath()
                            }
                            .controlSize(.small)

                            Button("浏览...") {
                                selectFile()
                            }
                            .controlSize(.small)
                        }

                        if FileManager.default.isExecutableFile(atPath: model.m1ddcPath) {
                            HStack(spacing: 4) {
                                Circle()
                                    .fill(Color.green)
                                    .frame(width: 6, height: 6)
                                Text("已检测到有效 m1ddc 工具")
                                    .font(.system(size: 11))
                                    .foregroundColor(.green)
                            }
                        } else {
                            HStack(spacing: 4) {
                                Image(systemName: "exclamationmark.triangle.fill")
                                    .foregroundColor(.orange)
                                    .font(.system(size: 11))
                                Text("未在指定路径找到可执行文件，请确保已安装 (brew install m1ddc)")
                                    .font(.system(size: 11))
                                    .foregroundColor(.orange)
                            }
                        }

                        HStack(spacing: 6) {
                            Text("I²C 防抖延迟")
                                .font(.system(size: 12, weight: .medium))
                                .foregroundColor(.secondary)

                            Spacer()

                            TextField("", value: $model.throttleDelay, format: .number)
                                .textFieldStyle(.roundedBorder)
                                .frame(width: 60)
                                .font(.system(size: 12, design: .monospaced))

                            Text("ms")
                                .font(.system(size: 11))
                                .foregroundColor(.secondary)
                        }
                    }
                }

                // HUD 设置
                settingsSection(title: "亮度 HUD") {
                    VStack(alignment: .leading, spacing: 10) {
                        settingsToggle(label: "显示浮动 HUD", isOn: $model.showBrightnessHud)

                        if model.showBrightnessHud {
                            settingsPicker(label: "HUD 样式", selection: $model.hudStyle, items: HudStyle.allCases)
                            settingsPicker(label: "HUD 位置", selection: $model.hudPosition, items: HudPosition.allCases)

                            HStack {
                                Text("显示时长")
                                    .font(.system(size: 12, weight: .medium))
                                    .foregroundColor(.secondary)

                                Spacer()

                                Slider(value: $model.hudDuration, in: 0.5...5.0, step: 0.1)
                                    .frame(width: 160)

                                Text(String(format: "%.1fs", model.hudDuration))
                                    .font(.system(size: 11, design: .monospaced))
                                    .foregroundColor(.secondary)
                                    .frame(width: 36, alignment: .trailing)
                            }
                        }
                    }
                }

                // 重置
                settingsSection(title: "数据管理") {
                    HStack {
                        Text("恢复所有设置项为出厂默认值")
                            .font(.system(size: 12))
                            .foregroundColor(.secondary)

                        Spacer()

                        Button("重置设置") {
                            showResetConfirm = true
                        }
                        .controlSize(.small)
                        .alert("确认重置", isPresented: $showResetConfirm) {
                            Button("取消", role: .cancel) { }
                            Button("重置", role: .destructive) {
                                model.resetToDefaults()
                            }
                        } message: {
                            Text("所有设置将恢复为默认值，此操作不可撤销。")
                        }
                    }
                }
            }
            .padding(20)
        }
    }

    // MARK: - 显示器设置

    private var displayTab: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 24) {
                // 亮度范围
                settingsSection(title: "亮度范围") {
                    VStack(alignment: .leading, spacing: 10) {
                        HStack {
                            Text("调节步长")
                                .font(.system(size: 12, weight: .medium))
                                .foregroundColor(.secondary)

                            Spacer()

                            Picker("", selection: $model.brightnessStep) {
                                Text("1").tag(1)
                                Text("2").tag(2)
                                Text("5").tag(5)
                                Text("10").tag(10)
                                Text("20").tag(20)
                            }
                            .pickerStyle(.segmented)
                            .frame(width: 280)
                        }

                        HStack {
                            Text("最小亮度")
                                .font(.system(size: 12, weight: .medium))
                                .foregroundColor(.secondary)

                            Spacer()

                            Slider(value: Binding(
                                get: { Double(model.brightnessMin) },
                                set: { model.brightnessMin = Int($0) }
                            ), in: 0...50, step: 5)
                            .frame(width: 160)

                            Text("\(model.brightnessMin)%")
                                .font(.system(size: 11, design: .monospaced))
                                .foregroundColor(.secondary)
                                .frame(width: 36, alignment: .trailing)
                        }

                        HStack {
                            Text("最大亮度")
                                .font(.system(size: 12, weight: .medium))
                                .foregroundColor(.secondary)

                            Spacer()

                            Slider(value: Binding(
                                get: { Double(model.brightnessMax) },
                                set: { model.brightnessMax = Int($0) }
                            ), in: 50...100, step: 5)
                            .frame(width: 160)

                            Text("\(model.brightnessMax)%")
                                .font(.system(size: 11, design: .monospaced))
                                .foregroundColor(.secondary)
                                .frame(width: 36, alignment: .trailing)
                        }

                        Divider().background(Color.white.opacity(0.06))

                        settingsToggle(
                            label: "双屏同步调节（亮度与信号源）",
                            isOn: $model.syncAllDisplaysBrightness,
                            description: "开启后，调节亮度或切换信号源时将同步应用到所有已连接显示器"
                        )
                    }
                }

                // 输入源配置
                settingsSection(title: "输入源 (DDC/CI VCP 0x60)") {
                    VStack(spacing: 12) {
                        inputSourceRow(label: "输入源 A", name: $model.inputSourceAName, vcpCode: $model.inputSourceA)
                        Divider().background(Color.white.opacity(0.06))
                        inputSourceRow(label: "输入源 B", name: $model.inputSourceBName, vcpCode: $model.inputSourceB)
                    }
                }

                // VCP 参考表
                settingsSection(title: "VCP Code 参考") {
                    VStack(alignment: .leading, spacing: 4) {
                        vcpReferenceRow(code: "15", name: "DisplayPort")
                        vcpReferenceRow(code: "17", name: "HDMI-1")
                        vcpReferenceRow(code: "18", name: "HDMI-2")
                        vcpReferenceRow(code: "27", name: "USB-C")
                    }
                }

                // 已连接显示器
                settingsSection(title: "已连接显示器") {
                    VStack(alignment: .leading, spacing: 6) {
                        ForEach(ScreenLocator.allDisplayInfo(), id: \.self) { info in
                            HStack(spacing: 8) {
                                Image(systemName: "display")
                                    .foregroundColor(.secondary)
                                    .font(.system(size: 11))
                                Text(info)
                                    .font(.system(size: 11, design: .monospaced))
                                    .foregroundColor(.primary)
                            }
                        }
                    }
                }
            }
            .padding(20)
        }
    }

    // MARK: - 声音设置

    private var audioTab: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 24) {

                // 音量控制
                settingsSection(title: "音量控制 (Volume Control)") {
                    VStack(alignment: .leading, spacing: 14) {
                        
                        settingsToggle(
                            label: "拦截音量键",
                            isOn: $model.interceptVolume,
                            description: "开启拦截以阻止原生音量事件，交由工具箱接管处理"
                        )
                        if model.interceptVolume {
                            settingsToggle(
                                label: "自动检测音频输出并切换",
                                isOn: $model.autoDetectAudioOutput,
                                description: "随 macOS 默认音频输出设备自动切换控制目标（Cary / 显示器 / 系统）"
                            )
                            .padding(.leading, 24)

                            HStack {
                                Text("控制目标:")
                                    .font(.system(size: 11))
                                    .foregroundColor(.secondary)
                                Picker("", selection: $model.volumeControlTarget) {
                                    Text("仅外接显示器 (DDC)").tag(0)
                                    Text("Mac 系统自带硬件").tag(1)
                                    Text("内外硬件同步联动").tag(2)
                                    Text("Cary Audio网络播放器").tag(3)
                                }
                                .pickerStyle(.menu)
                                .frame(width: 170)
                            }
                            .padding(.leading, 24)
                            
                            if model.volumeControlTarget == 3 || model.autoDetectAudioOutput {
                                VStack(alignment: .leading, spacing: 6) {
                                    if model.autoDetectAudioOutput {
                                        HStack {
                                            Text("Cary 关联输出:")
                                                .font(.system(size: 11))
                                                .foregroundColor(.secondary)
                                            Picker("", selection: $model.caryAudioOutputDeviceName) {
                                                Text("自动识别 (SMSL / Cary / AiOS)").tag("")
                                                ForEach(audioManager.outputDevices) { dev in
                                                    Text(dev.name).tag(dev.name)
                                                }
                                            }
                                            .pickerStyle(.menu)
                                            .frame(width: 195)
                                        }
                                    }

                                    HStack {
                                        Text("设备 IPv4:")
                                            .font(.system(size: 11))
                                            .foregroundColor(.secondary)
                                        TextField("例如: 192.168.1.100", text: $model.caryAudioIP)
                                            .textFieldStyle(.roundedBorder)
                                            .frame(width: 130)
                                            .font(.system(size: 11, design: .monospaced))
                                        
                                        Button("连接测试") {
                                            if !model.caryAudioIP.isEmpty {
                                                testConnStatus = "测试中..."
                                                CaryAudioController.shared.connect(ip: model.caryAudioIP) { success in
                                                    DispatchQueue.main.async {
                                                        testConnStatus = success ? "成功 ✔" : "失败 ✘"
                                                        DispatchQueue.main.asyncAfter(deadline: .now() + 2.5) {
                                                            if testConnStatus == "成功 ✔" || testConnStatus == "失败 ✘" {
                                                                testConnStatus = nil
                                                            }
                                                        }
                                                    }
                                                }
                                            }
                                        }
                                        .controlSize(.mini)
                                        .focusable(false)

                                        if let status = testConnStatus {
                                            Text(status)
                                                .font(.system(size: 11))
                                                .foregroundColor(status.contains("成功") ? .green : status.contains("失败") ? .red : .yellow)
                                        }
                                    }
                                    
                                    HStack(spacing: 12) {
                                        HStack(spacing: 4) {
                                            Text("下限:")
                                                .font(.system(size: 11))
                                                .foregroundColor(.secondary)
                                            TextField("", value: $model.caryVolumeMin, formatter: NumberFormatter())
                                                .textFieldStyle(.roundedBorder)
                                                .frame(width: 40)
                                                .font(.system(size: 11))
                                        }
                                        HStack(spacing: 4) {
                                            Text("上限:")
                                                .font(.system(size: 11))
                                                .foregroundColor(.secondary)
                                            TextField("", value: $model.caryVolumeMax, formatter: NumberFormatter())
                                                .textFieldStyle(.roundedBorder)
                                                .frame(width: 40)
                                                .font(.system(size: 11))
                                        }
                                    }
                                }
                                .padding(.leading, 24)
                            }
                        }

                        Divider().background(Color.white.opacity(0.06))

                        HStack {
                            Text("音量步长")
                                .font(.system(size: 12, weight: .medium))
                                .foregroundColor(.secondary)

                            Spacer()

                            Picker("", selection: $model.volumeStep) {
                                Text("1").tag(1)
                                Text("2").tag(2)
                                Text("5").tag(5)
                                Text("10").tag(10)
                                Text("20").tag(20)
                            }
                            .pickerStyle(.segmented)
                            .frame(width: 280)
                        }

                    }
                }

                if model.volumeControlTarget == 3 {
                    // TCP 音量控制指令配置
                    settingsSection(title: "自定义 TCP 控制信号 (Cary Audio)") {
                        VStack(spacing: 12) {
                            tcpCommandRow(label: "状态查询信号", text: $model.tcpStatusCmd, placeholder: "status")
                            Divider().background(Color.white.opacity(0.06))
                            tcpCommandRow(label: "增加音量信号", text: $model.tcpVolUpCmd, placeholder: "留空则使用绝对数值设定")
                            Divider().background(Color.white.opacity(0.06))
                            tcpCommandRow(label: "减小音量信号", text: $model.tcpVolDownCmd, placeholder: "留空则使用绝对数值设定")
                            Divider().background(Color.white.opacity(0.06))
                            tcpCommandRow(label: "静音控制信号", text: $model.tcpMuteCmd, placeholder: "留空则不执行硬件静音")
                            Divider().background(Color.white.opacity(0.06))
                            tcpCommandRow(label: "绝对设置信号", text: $model.tcpVolSetCmd, placeholder: "dmsvolume %d")
                        }
                    }

                    // TCP 命令参考表
                    settingsSection(title: "TCP 信号说明参考") {
                        VStack(alignment: .leading, spacing: 4) {
                            vcpReferenceRow(code: "status", name: "设备拉取当前音乐播放状态和绝对音量等数据", codeWidth: 85)
                            vcpReferenceRow(code: "(留空)", name: "若增加/减小信号留空，将自动使用绝对设置信号", codeWidth: 85)
                            vcpReferenceRow(code: "volume +5", name: "部分播放器支持相对增加音量", codeWidth: 85)
                            vcpReferenceRow(code: "dmsvolume %d", name: "%d 将自动映射替换为要设置的对应绝对音量数值", codeWidth: 85)
                        }
                    }
                }
            }
            .padding(20)
        }
    }

    // MARK: - 按键与信号设置

    private var keysTab: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 24) {
                // 按键拦截开关与目标设置
                settingsSection(title: "控制设置 (Control Settings)") {
                    VStack(alignment: .leading, spacing: 14) {
                        
                        // 亮度控制组
                        VStack(alignment: .leading, spacing: 8) {
                            settingsToggle(
                                label: "拦截亮度键",
                                isOn: $model.interceptF1F2,
                                description: "开启拦截以阻止原生亮度事件，交由工具箱接管处理"
                            )
                            if model.interceptF1F2 {
                                HStack {
                                    Text("控制目标:")
                                        .font(.system(size: 11))
                                        .foregroundColor(.secondary)
                                    Picker("", selection: $model.brightnessControlTarget) {
                                        Text("仅外接显示器 (DDC)").tag(0)
                                        Text("Mac 系统自带硬件").tag(1)
                                        Text("内外硬件同步联动").tag(2)
                                    }
                                    .pickerStyle(.menu)
                                    .frame(width: 160)
                                }
                                .padding(.leading, 24)

                                settingsToggle(
                                    label: "双屏同步调节（亮度与信号源）",
                                    isOn: $model.syncAllDisplaysBrightness,
                                    description: "开启后，调节亮度或切换信号源时同步应用到所有已连接的显示器"
                                )
                                .padding(.leading, 24)
                            }
                        }

                        Divider().background(Color.white.opacity(0.06))

                        settingsToggle(
                            label: "拦截输入源切换键",
                            isOn: $model.interceptF4,
                            description: "阻止屏幕默认行为（如 Launchpad），改为切换 DDC/CI"
                        )
                    }
                }

                // 自定义按键绑定
                settingsSection(title: "按键绑定") {
                    VStack(alignment: .leading, spacing: 12) {
                        Text("点击按钮后按下你想绑定的键，支持 Apple 原生键盘和 Keychron 等第三方键盘。")
                            .font(.system(size: 10))
                            .foregroundColor(.secondary.opacity(0.7))
                            .lineSpacing(2)

                        KeyRecorderRow(
                            label: "亮度增加",
                            icon: "sun.max.fill",
                            mediaKeyCode: $model.keyBrightnessUp,
                            scanCode: $model.scanBrightnessUp
                        )

                        KeyRecorderRow(
                            label: "亮度降低",
                            icon: "sun.min.fill",
                            mediaKeyCode: $model.keyBrightnessDown,
                            scanCode: $model.scanBrightnessDown
                        )

                        KeyRecorderRow(
                            label: "输入源切换",
                            icon: "rectangle.on.rectangle",
                            mediaKeyCode: $model.keyInputSwitch,
                            scanCode: $model.scanInputSwitch
                        )

                        KeyRecorderRow(
                            label: "音量增加",
                            icon: "speaker.wave.3.fill",
                            mediaKeyCode: $model.keyVolumeUp,
                            scanCode: $model.scanVolumeUp
                        )

                        KeyRecorderRow(
                            label: "音量降低",
                            icon: "speaker.wave.1.fill",
                            mediaKeyCode: $model.keyVolumeDown,
                            scanCode: $model.scanVolumeDown
                        )

                        KeyRecorderRow(
                            label: "静音切换",
                            icon: "speaker.slash.fill",
                            mediaKeyCode: $model.keyVolumeMute,
                            scanCode: $model.scanVolumeMute
                        )
                    }
                }

                // DDC/CI 信号自定义
                settingsSection(title: "DDC/CI 信号 (VCP Code)") {
                    VStack(alignment: .leading, spacing: 12) {
                        Text("不同品牌显示器可能使用不同的 VCP Code。如果默认值不工作，可在此更换。")
                            .font(.system(size: 10))
                            .foregroundColor(.secondary.opacity(0.7))
                            .lineSpacing(2)

                        // 亮度 VCP
                        HStack {
                            Image(systemName: "sun.max.fill")
                                .font(.system(size: 11))
                                .foregroundColor(Color(hue: 0.10, saturation: 0.80, brightness: 0.95))
                                .frame(width: 16)

                            Text("亮度信号")
                                .font(.system(size: 12, weight: .medium))
                                .foregroundColor(.primary)

                            Spacer()

                            Picker("", selection: $model.brightnessVcpParam) {
                                ForEach(VcpParamOption.brightnessOptions) { opt in
                                    Text(opt.displayName).tag(opt.param)
                                }
                            }
                            .pickerStyle(.menu)
                            .frame(width: 220)
                        }

                        // 自定义 VCP 输入
                        HStack {
                            Image(systemName: "chevron.left.forwardslash.chevron.right")
                                .font(.system(size: 10))
                                .foregroundColor(.secondary)
                                .frame(width: 16)

                            Text("自定义 m1ddc 参数")
                                .font(.system(size: 11))
                                .foregroundColor(.secondary)

                            Spacer()

                            TextField("luminance", text: $model.brightnessVcpParam)
                                .textFieldStyle(.roundedBorder)
                                .frame(width: 120)
                                .font(.system(size: 11, design: .monospaced))
                        }

                        Divider().background(Color.white.opacity(0.06))

                        // 输入源 VCP
                        HStack {
                            Image(systemName: "rectangle.on.rectangle")
                                .font(.system(size: 11))
                                .foregroundColor(Color(hue: 0.55, saturation: 0.70, brightness: 0.90))
                                .frame(width: 16)

                            Text("输入源信号")
                                .font(.system(size: 12, weight: .medium))
                                .foregroundColor(.primary)

                            Spacer()

                            Picker("", selection: $model.inputVcpParam) {
                                ForEach(VcpParamOption.inputOptions) { opt in
                                    Text(opt.displayName).tag(opt.param)
                                }
                            }
                            .pickerStyle(.menu)
                            .frame(width: 220)
                        }

                        // 输入源切换冷却
                        HStack {
                            Image(systemName: "timer")
                                .font(.system(size: 11))
                                .foregroundColor(.secondary)
                                .frame(width: 16)

                            Text("切换冷却时间")
                                .font(.system(size: 12, weight: .medium))
                                .foregroundColor(.secondary)

                            Spacer()

                            Slider(value: Binding(
                                get: { Double(model.inputSwitchCooldown) },
                                set: { model.inputSwitchCooldown = Int($0) }
                            ), in: 200...3000, step: 100)
                            .frame(width: 130)

                            Text("\(model.inputSwitchCooldown)ms")
                                .font(.system(size: 10, design: .monospaced))
                                .foregroundColor(.secondary)
                                .frame(width: 50, alignment: .trailing)
                        }
                    }
                }

                // m1ddc 命令参考
                settingsSection(title: "m1ddc 命令参考") {
                    VStack(alignment: .leading, spacing: 6) {
                        cmdRefRow(cmd: "get luminance",     desc: "读取亮度 (VCP 0x10)")
                        cmdRefRow(cmd: "set luminance 80",  desc: "设置亮度为 80")
                        cmdRefRow(cmd: "get contrast",      desc: "读取对比度 (VCP 0x12)")
                        cmdRefRow(cmd: "get input",         desc: "读取当前输入源 (VCP 0x60)")
                        cmdRefRow(cmd: "set input 27",      desc: "切换到 USB-C")
                        cmdRefRow(cmd: "get 0x10",          desc: "使用原始 VCP 十六进制码")
                    }
                }

                // CGEventTap 状态
                settingsSection(title: "底层引擎") {
                    VStack(alignment: .leading, spacing: 8) {
                        HStack(spacing: 8) {
                            Circle()
                                .fill(Color.green)
                                .frame(width: 7, height: 7)
                            Text("CGEventTap (cgSessionEventTap)")
                                .font(.system(size: 11, design: .monospaced))
                                .foregroundColor(.primary)
                        }

                        Text("挂载点: headInsertEventTap\n模式: defaultTap (可吞噬事件)\n监听: NX_SYSDEFINED (CGEventType 14)")
                            .font(.system(size: 10, design: .monospaced))
                            .foregroundColor(.secondary)
                            .lineSpacing(3)
                    }
                }
            }
            .padding(20)
        }
    }

    /// 媒体键选择器行
    private func mediaKeyPicker(label: String, icon: String, selection: Binding<Int>) -> some View {
        HStack(spacing: 8) {
            Image(systemName: icon)
                .font(.system(size: 11))
                .foregroundColor(Color(hue: 0.10, saturation: 0.80, brightness: 0.95))
                .frame(width: 16)

            Text(label)
                .font(.system(size: 12, weight: .medium))
                .foregroundColor(.primary)

            Spacer()

            Picker("", selection: selection) {
                ForEach(NxMediaKeyOption.commonKeys) { key in
                    Text(key.displayName).tag(key.code)
                }
            }
            .pickerStyle(.menu)
            .frame(width: 230)
        }
    }

    /// 扫描码输入行
    private func scancodeRow(label: String, icon: String, value: Binding<Int>, defaultHint: String) -> some View {
        HStack(spacing: 8) {
            Image(systemName: icon)
                .font(.system(size: 11))
                .foregroundColor(Color(hue: 0.55, saturation: 0.70, brightness: 0.90))
                .frame(width: 16)

            Text(label)
                .font(.system(size: 12, weight: .medium))
                .foregroundColor(.primary)

            Spacer()

            TextField("scancode", value: value, format: .number)
                .textFieldStyle(.roundedBorder)
                .frame(width: 60)
                .font(.system(size: 11, design: .monospaced))

            Text(defaultHint)
                .font(.system(size: 9))
                .foregroundColor(.secondary.opacity(0.4))
                .frame(width: 55, alignment: .leading)
        }
    }

    /// m1ddc 命令参考行
    private func cmdRefRow(cmd: String, desc: String) -> some View {
        HStack(spacing: 8) {
            Text("m1ddc display 1 \(cmd)")
                .font(.system(size: 10, design: .monospaced))
                .foregroundColor(Color(hue: 0.10, saturation: 0.80, brightness: 0.95))
                .frame(maxWidth: .infinity, alignment: .leading)

            Text(desc)
                .font(.system(size: 10))
                .foregroundColor(.secondary.opacity(0.6))
        }
    }

    // MARK: - 关于

    private var aboutTab: some View {
        VStack(spacing: 20) {
            Spacer()

            if let appIcon = NSImage(named: NSImage.applicationIconName) {
                Image(nsImage: appIcon)
                    .resizable()
                    .frame(width: 80, height: 80)
            } else {
                ZStack {
                    Circle()
                        .fill(
                            LinearGradient(
                                colors: [
                                    Color(hue: 0.10, saturation: 0.85, brightness: 0.95),
                                    Color(hue: 0.06, saturation: 0.90, brightness: 0.85),
                                ],
                                startPoint: .topLeading,
                                endPoint: .bottomTrailing
                            )
                        )
                        .frame(width: 72, height: 72)
                    
                    Image(systemName: "sun.max.fill")
                        .font(.system(size: 32, weight: .medium))
                        .foregroundColor(.white)
                }
            }

            VStack(spacing: 4) {
                Text("Lumina")
                    .font(.system(size: 18, weight: .semibold, design: .rounded))

                Text("Version \(Bundle.main.fullVersionString)")
                    .font(.system(size: 12, design: .monospaced))
                    .foregroundColor(.secondary)
            }

            Text("通过 CGEventTap 拦截 Mac 键盘媒体键，\n直接在底层控制高级功放与外接显示器硬件。")
                .font(.system(size: 12))
                .foregroundColor(.secondary)
                .multilineTextAlignment(.center)
                .lineSpacing(4)

            VStack(spacing: 4) {
                Text("协议说明与开源致谢")
                    .font(.system(size: 11, weight: .semibold))
                    .foregroundColor(.secondary.opacity(0.8))
                    .padding(.bottom, 2)

                Text("• 原生核心依赖：m1ddc (MIT License)")
                    .font(.system(size: 10))
                    .foregroundColor(.secondary.opacity(0.6))
                    
                Text("• 数据交互引擎：基于 DDC/CI 及 MPD 网络协议深度联调")
                    .font(.system(size: 10))
                    .foregroundColor(.secondary.opacity(0.6))

                Text("• Lumina Application 采用 MIT License 授权开源")
                    .font(.system(size: 10))
                    .foregroundColor(.secondary.opacity(0.6))
            }
            .padding(.top, 10)

            Spacer()
        }
        .frame(maxWidth: .infinity)
    }

    // MARK: - 通用复用组件

    private func settingsSection<Content: View>(title: String, @ViewBuilder content: () -> Content) -> some View {
        VStack(alignment: .leading, spacing: 10) {
            Text(title)
                .font(.system(size: 11, weight: .semibold))
                .foregroundColor(.secondary)
                .textCase(.uppercase)
                .tracking(0.5)
                .padding(.leading, 2)

            VStack(alignment: .leading, spacing: 0) {
                content()
            }
            .padding(16)
            .background(
                RoundedRectangle(cornerRadius: 12, style: .continuous)
                    .fill(Color.white.opacity(0.04))
                    .overlay(
                        RoundedRectangle(cornerRadius: 12, style: .continuous)
                            .strokeBorder(Color.white.opacity(0.08), lineWidth: 1)
                    )
            )
        }
    }

    /// 带描述的 Toggle 行
    private func settingsToggle(label: String, isOn: Binding<Bool>, description: String? = nil) -> some View {
        VStack(alignment: .leading, spacing: 3) {
            HStack {
                Text(label)
                    .font(.system(size: 12, weight: .medium))
                    .foregroundColor(.primary)

                Spacer()

                Toggle("", isOn: isOn)
                    .toggleStyle(.switch)
                    .controlSize(.small)
            }

            if let desc = description {
                Text(desc)
                    .font(.system(size: 10))
                    .foregroundColor(.secondary.opacity(0.7))
            }
        }
    }

    /// 通用 Picker 行
    private func settingsPicker<T: Identifiable & Hashable>(
        label: String,
        selection: Binding<T>,
        items: [T],
        displayName: ((T) -> String)? = nil,
        icon: ((T) -> String)? = nil
    ) -> some View where T: CaseIterable {
        HStack {
            Text(label)
                .font(.system(size: 12, weight: .medium))
                .foregroundColor(.secondary)

            Spacer()

            Picker("", selection: selection) {
                ForEach(items, id: \.id) { item in
                    if let dn = displayName {
                        Text(dn(item)).tag(item)
                    } else if let hudStyle = item as? HudStyle {
                        HStack(spacing: 4) {
                            Image(systemName: hudStyle.icon)
                            Text(hudStyle.displayName)
                        }.tag(item)
                    } else if let hudPos = item as? HudPosition {
                        HStack(spacing: 4) {
                            Image(systemName: hudPos.icon)
                            Text(hudPos.displayName)
                        }.tag(item)
                    } else {
                        Text("\(item.id)").tag(item)
                    }
                }
            }
            .pickerStyle(.menu)
            .frame(width: 140)
        }
    }

    private func keyMappingRow(key: String, icon: String, action: String, enabled: Bool = true) -> some View {
        HStack(spacing: 10) {
            Text(key)
                .font(.system(size: 11, weight: .bold, design: .monospaced))
                .foregroundColor(enabled ? .white : .secondary)
                .frame(width: 32, height: 24)
                .background(
                    RoundedRectangle(cornerRadius: 5)
                        .fill(Color.white.opacity(enabled ? 0.1 : 0.04))
                        .overlay(
                            RoundedRectangle(cornerRadius: 5)
                                .strokeBorder(Color.white.opacity(0.15), lineWidth: 1)
                        )
                )

            Image(systemName: icon)
                .font(.system(size: 12))
                .foregroundColor(
                    enabled
                        ? Color(hue: 0.10, saturation: 0.80, brightness: 0.95)
                        : .secondary.opacity(0.5)
                )

            Text(action)
                .font(.system(size: 12))
                .foregroundColor(enabled ? .primary : .secondary)

            Spacer()

            if !enabled {
                Text("已禁用")
                    .font(.system(size: 10, weight: .medium))
                    .foregroundColor(.secondary.opacity(0.5))
                    .padding(.horizontal, 6)
                    .padding(.vertical, 2)
                    .background(
                        Capsule()
                            .fill(Color.white.opacity(0.06))
                    )
            }
        }
    }

    private static let presetInputSources: [(code: Int, name: String)] = [
        (27, "USB-C"),
        (15, "DisplayPort"),
        (16, "DisplayPort-2"),
        (17, "HDMI-1"),
        (18, "HDMI-2"),
    ]

    private func inputSourceRow(label: String, name: Binding<String>, vcpCode: Binding<Int>) -> some View {
        let presetCodes = Set(Self.presetInputSources.map { $0.code })
        let isCustom = !presetCodes.contains(vcpCode.wrappedValue)

        return HStack(spacing: 12) {
            Text(label)
                .font(.system(size: 12, weight: .medium))
                .foregroundColor(.secondary)
                .frame(width: 70, alignment: .leading)

            Picker("", selection: Binding<Int>(
                get: {
                    isCustom ? -1 : vcpCode.wrappedValue
                },
                set: { newCode in
                    if newCode == -1 {
                        // 切换到自定义模式，若当前是预设值则先保留一个非预设值或引导输入
                        if presetCodes.contains(vcpCode.wrappedValue) {
                            vcpCode.wrappedValue = 0
                            name.wrappedValue = "自定义"
                        }
                    } else if let matched = Self.presetInputSources.first(where: { $0.code == newCode }) {
                        vcpCode.wrappedValue = matched.code
                        name.wrappedValue = matched.name
                    }
                }
            )) {
                ForEach(Self.presetInputSources, id: \.code) { item in
                    Text("\(item.name) (VCP \(item.code))").tag(item.code)
                }
                Divider()
                Text("自定义...").tag(-1)
            }
            .pickerStyle(.menu)
            .frame(width: 185)
            .focusable(false)

            if isCustom {
                TextField("名称", text: name)
                    .textFieldStyle(.roundedBorder)
                    .frame(width: 90)
                    .font(.system(size: 12))

                Text("VCP:")
                    .font(.system(size: 11))
                    .foregroundColor(.secondary)

                TextField("", value: vcpCode, format: .number)
                    .textFieldStyle(.roundedBorder)
                    .frame(width: 50)
                    .font(.system(size: 12, design: .monospaced))
            }

            Spacer()
        }
    }

    private func tcpCommandRow(label: String, text: Binding<String>, placeholder: String) -> some View {
        HStack(spacing: 12) {
            Text(label)
                .font(.system(size: 12, weight: .medium))
                .foregroundColor(.secondary)
                .frame(width: 80, alignment: .leading)

            TextField(placeholder, text: text)
                .textFieldStyle(.roundedBorder)
                .font(.system(size: 12, design: .monospaced))
        }
    }

    private func vcpReferenceRow(code: String, name: String, codeWidth: CGFloat = 30) -> some View {
        HStack(spacing: 8) {
            Text(code)
                .font(.system(size: 11, weight: .medium, design: .monospaced))
                .foregroundColor(Color(hue: 0.10, saturation: 0.80, brightness: 0.95))
                .frame(width: codeWidth, alignment: .trailing)

            Text("→")
                .font(.system(size: 10))
                .foregroundColor(.secondary.opacity(0.6))

            Text(name)
                .font(.system(size: 11))
                .foregroundColor(.primary)
        }
    }

    private func selectFile() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = true
        panel.canChooseDirectories = false
        panel.allowsMultipleSelection = false
        panel.message = "选择 m1ddc 可执行文件"

        if panel.runModal() == .OK, let url = panel.url {
            model.m1ddcPath = url.path
        }
    }
}

// MARK: - 标签页枚举

enum SettingsTab {
    case general
    case display
    case audio
    case keys
    case about
}

// MARK: - 按键录制器（macOS 风格 "按下任意键" 捕获）

/// 按键录制行：图标 + 标签 + 录制按钮
struct KeyRecorderRow: View {
    let label: String
    let icon: String
    @Binding var mediaKeyCode: Int
    @Binding var scanCode: Int

    var body: some View {
        HStack(spacing: 8) {
            Image(systemName: icon)
                .font(.system(size: 11))
                .foregroundColor(Color(hue: 0.10, saturation: 0.80, brightness: 0.95))
                .frame(width: 16)

            Text(label)
                .font(.system(size: 12, weight: .medium))
                .foregroundColor(.primary)

            Spacer()

            KeyRecorderButton(mediaKeyCode: $mediaKeyCode, scanCode: $scanCode)
        }
    }
}

/// 按下任意键捕获按钮
///
/// 点击后进入录制模式，显示「按下任意键...」，
/// 捕获下一个按键事件（同时支持 NX_SYSDEFINED 媒体键和标准键盘键），
/// 完成后自动退出录制模式。
struct KeyRecorderButton: View {
    @Binding var mediaKeyCode: Int
    @Binding var scanCode: Int

    @State private var isRecording = false
    @State private var displayText = ""

    /// 监听 MediaKeyInterceptor 广播的底层事件
    private let capturePublisher = NotificationCenter.default.publisher(for: NSNotification.Name("KeyRecorderCaptured"))

    /// 已知的媒体键名称映射
    private static let mediaKeyNames: [Int: String] = [
        0: "Sound Up", 1: "Sound Down",
        2: "Brightness Up (F2)", 3: "Brightness Down (F1)",
        7: "Mute", 11: "Contrast Up", 12: "Contrast Down",
        14: "Eject", 16: "Launchpad (F4)",
        17: "Next", 18: "Previous", 20: "Rewind",
        21: "KB Light Up", 22: "KB Light Down",
        131: "Launchpad Alt",
    ]

    /// 已知的键盘 scancode 名称映射
    private static let scancodeNames: [Int: String] = [
        122: "F1", 120: "F2", 99: "F3", 118: "F4",
        96: "F5", 97: "F6", 98: "F7", 100: "F8",
        101: "F9", 109: "F10", 103: "F11", 111: "F12",
        144: "Brightness Down", 145: "Brightness Up",
        160: "Mission Control", 131: "Launchpad",
        130: "Dashboard", 105: "F13", 107: "F14", 113: "F15",
    ]

    var body: some View {
        Button(action: {
            if isRecording {
                stopRecording()
            } else {
                startRecording()
            }
        }) {
            HStack(spacing: 6) {
                if isRecording {
                    Circle()
                        .fill(Color.red)
                        .frame(width: 6, height: 6)
                    Text("按下任意键...")
                        .font(.system(size: 11, weight: .medium))
                        .foregroundColor(.white)
                } else {
                    VStack(alignment: .leading, spacing: 2) {
                        Text(" \(Self.mediaKeyNames[mediaKeyCode] ?? "未知") (key:\(mediaKeyCode))")
                            .foregroundColor(.secondary)
                        Text("\(Self.scancodeNames[scanCode] ?? "未知") (scan:\(scanCode))")
                            .foregroundColor(.primary)
                    }
                    .font(.system(size: 10, weight: .medium, design: .monospaced))
                }
            }
            .padding(.horizontal, 12)
            .padding(.vertical, 6)
            .frame(minWidth: 160, alignment: .center)
            .background(
                RoundedRectangle(cornerRadius: 6)
                    .fill(isRecording ? Color.red.opacity(0.15) : Color.white.opacity(0.06))
                    .overlay(
                        RoundedRectangle(cornerRadius: 6)
                            .strokeBorder(
                                isRecording ? Color.red.opacity(0.5) : Color.white.opacity(0.12),
                                lineWidth: 1
                            )
                    )
            )
        }
        .buttonStyle(.plain)
        .onDisappear {
            if isRecording { stopRecording() }
        }
        // 监听底层 CGEventTap 拦截后发出的通知
        .onReceive(capturePublisher) { notification in
            guard isRecording,
                  let userInfo = notification.userInfo,
                  let type = userInfo["type"] as? String,
                  let code = userInfo["code"] as? Int else { return }

            if type == "media" {
                self.mediaKeyCode = code
                ShanghaiLogger.shared.info("Media key recorded: NX_KEYTYPE=\(code) (\(Self.mediaKeyNames[code] ?? "Unknown"))")
            } else if type == "scan" {
                // 如果用户按下 退格 Delete(51) 或 Escape(53)，则清除绑定
                if code == 51 || code == 53 {
                    self.mediaKeyCode = -1
                    self.scanCode = -1
                    ShanghaiLogger.shared.info("Keyboard key binding cleared (清除为 -1)")
                } else {
                    self.scanCode = code
                    ShanghaiLogger.shared.info("Keyboard key recorded: scancode=\(code) (\(Self.scancodeNames[code] ?? "Unknown"))")
                }
            }
            self.stopRecording()
        }
    }

    /// 开始录制
    private func startRecording() {
        isRecording = true
        SettingsModel.shared.isRecordingKey = true
    }

    /// 停止录制
    private func stopRecording() {
        isRecording = false
        // 稍微延迟关闭全局录制状态，防止录制完成时系统把按键吞掉产生副作用
        // 或者产生并发冲突
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.1) {
            SettingsModel.shared.isRecordingKey = false
        }
    }
}
