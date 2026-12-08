//
//  BrightnessHudWindow.swift
//  DisplayToolbox
//
//  核心职责：亮度调节时弹出浮动 HUD 指示器。
//
//

import Cocoa
import SwiftUI

class BrightnessHudWindow {

    // MARK: - 动画配置

    private let fadeInDuration: TimeInterval = 0.15
    private let fadeOutDuration: TimeInterval = 0.4

    // MARK: - 内部状态

    private var panel: NSPanel?
    private let hudModel = HudDisplayModel()
    private var hideTimer: Timer?
    private var currentStyle: HudStyle?
    private let log = ShanghaiLogger.shared

    // MARK: - 公开方法

    func show(value: Int, screenIndex: Int, type: HudType = .brightness) {
        DispatchQueue.main.async { [weak self] in
            guard let self = self else { return }

            let settings = SettingsModel.shared
            let style = settings.hudStyle

            self.hudModel.value = value
            self.hudModel.displayIndex = screenIndex
            self.hudModel.type = type
            
            // 智能感知显示名称
            if type == .volume {
                if settings.volumeControlTarget == 1 {
                    self.hudModel.displayName = "系统音量"
                } else if settings.volumeControlTarget == 2 {
                    self.hudModel.displayName = "联动音量"
                } else if settings.volumeControlTarget == 3 {
                    self.hudModel.displayName = "Cary 网络播放器"
                } else {
                    self.hudModel.displayName = self.displayName(for: screenIndex)
                }
            } else {
                let baseName = self.displayName(for: screenIndex)
                self.hudModel.displayName = settings.syncAllDisplaysBrightness ? "\(baseName) · 同步" : baseName
            }

            // 样式变化时重建窗口
            if self.currentStyle != style {
                self.panel?.orderOut(nil)
                self.panel = nil
                self.currentStyle = style
            }

            if self.panel == nil {
                self.createPanel(style: style)
            }

            guard let panel = self.panel else { return }

            self.positionOnScreen(
                panel: panel,
                screenIndex: screenIndex,
                position: settings.hudPosition,
                style: style
            )

            if panel.isVisible {
                self.resetHideTimer()
                return
            }

            panel.alphaValue = 0
            panel.orderFrontRegardless()

            NSAnimationContext.runAnimationGroup { context in
                context.duration = self.fadeInDuration
                context.timingFunction = CAMediaTimingFunction(name: .easeIn)
                panel.animator().alphaValue = 1.0
            }

            self.resetHideTimer()
        }
    }

    func hideImmediately() {
        DispatchQueue.main.async { [weak self] in
            self?.hideTimer?.invalidate()
            self?.hideTimer = nil
            self?.panel?.orderOut(nil)
        }
    }

    // MARK: - 私有方法

    private func displayName(for screenIndex: Int) -> String {
        let screens = NSScreen.screens
        let idx = screenIndex - 1
        guard screens.indices.contains(idx) else { return "显示器 \(screenIndex)" }
        let screen = screens[idx]
        let screenNum = (screen.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? CGDirectDisplayID) ?? 0
        if CGDisplayIsBuiltin(screenNum) != 0 {
            return "内建显示屏"
        }
        return screen.localizedName
    }

    /// 创建 NSPanel
    ///
    /// 关键：NSHostingView 必须直接作为 panel.contentView，
    /// 不能嵌套在 NSVisualEffectView 或其他 NSView 中，
    /// 否则 SwiftUI 的 .glassEffect() 无法正确渲染折射效果。
    private func createPanel(style: HudStyle) {
        let size = style.panelSize

        let panel = NSPanel(
            contentRect: NSRect(x: 0, y: 0, width: size.width, height: size.height),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: true
        )

        panel.level = .floating
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = false
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .transient]
        panel.ignoresMouseEvents = true

        // 嵌入 SwiftUI 视图（直接作为 contentView，让 .glassEffect 正确工作）
        let rootView: AnyView
        switch style {
        case .classic:
            rootView = AnyView(ClassicHudView(model: hudModel))
        case .compact:
            rootView = AnyView(CompactHudView(model: hudModel))
        }

        let hostingView = NSHostingView(rootView: rootView)
        hostingView.frame = NSRect(origin: .zero, size: size)
        panel.contentView = hostingView

        self.panel = panel
    }

    private func positionOnScreen(panel: NSPanel, screenIndex: Int, position: HudPosition, style: HudStyle) {
        let screens = NSScreen.screens
        let targetIndex = min(screenIndex - 1, screens.count - 1)
        let targetScreen = screens.indices.contains(targetIndex)
            ? screens[targetIndex]
            : (NSScreen.main ?? screens[0])

        // 使用 frame（全屏区域）定位，不受 Dock 偏移影响
        let screenFrame = targetScreen.frame
        let size = style.panelSize
        let x = screenFrame.origin.x + (screenFrame.width - size.width) / 2

        // 计算 Dock 栏高度（frame 与 visibleFrame 底边差值）
        // Dock 隐藏或在左/右侧时此值为 0，使用 max 保证最小底边距一致
        let dockHeight = targetScreen.visibleFrame.origin.y - targetScreen.frame.origin.y
        let bottomInset = max(dockHeight, 80)

        let y: CGFloat
        switch position {
        case .topCenter:
            y = screenFrame.origin.y + screenFrame.height - size.height - 60
        case .center:
            y = screenFrame.origin.y + (screenFrame.height - size.height) / 2
        case .bottomCenter:
            // 底边距 = max(Dock高度, 80pt)，保证有无 Dock 位置一致
            y = screenFrame.origin.y + bottomInset + 20
        }

        panel.setFrameOrigin(NSPoint(x: x, y: y))
    }

    private func resetHideTimer() {
        hideTimer?.invalidate()
        let duration = SettingsModel.shared.hudDuration
        hideTimer = Timer.scheduledTimer(withTimeInterval: duration, repeats: false) { [weak self] _ in
            self?.fadeOut()
        }
    }

    private func fadeOut() {
        guard let panel = panel else { return }

        NSAnimationContext.runAnimationGroup({ context in
            context.duration = fadeOutDuration
            context.timingFunction = CAMediaTimingFunction(name: .easeOut)
            panel.animator().alphaValue = 0
        }, completionHandler: { [weak self] in
            self?.panel?.orderOut(nil)
        })
    }
}

// MARK: - HUD 数据类型与模型

enum HudType {
    case brightness
    case volume
}

class HudDisplayModel: ObservableObject {
    @Published var value: Int = 50
    @Published var displayIndex: Int = 1
    @Published var displayName: String = ""
    @Published var type: HudType = .brightness
}

// MARK: - HUD 样式枚举

enum HudStyle: String, CaseIterable, Identifiable {
    case classic = "classic"
    case compact = "compact"

    var id: String { rawValue }

    var displayName: String {
        switch self {
        case .classic: return "经典面板"
        case .compact: return "紧凑横条"
        }
    }

    var icon: String {
        switch self {
        case .classic: return "square.fill"
        case .compact: return "rectangle.fill"
        }
    }

    var panelSize: NSSize {
        switch self {
        case .classic: return NSSize(width: 200, height: 200)
        case .compact: return NSSize(width: 360, height: 70)
        }
    }
}

// MARK: - 设计令牌

private enum HudDesign {
    static let accentStart = Color(hue: 0.10, saturation: 0.75, brightness: 0.95)
    static let accentEnd = Color(hue: 0.06, saturation: 0.85, brightness: 0.90)
    static let accentGradient = LinearGradient(
        colors: [accentEnd, accentStart],
        startPoint: .leading,
        endPoint: .trailing
    )
}

// MARK: - 经典方形 HUD 视图

struct ClassicHudView: View {

    @ObservedObject var model: HudDisplayModel

    var body: some View {
        VStack(spacing: 16) {
            Image(systemName: mainIcon)
                .font(.system(size: 42, weight: .light))
                .foregroundStyle(
                    LinearGradient(
                        colors: [HudDesign.accentStart, HudDesign.accentEnd],
                        startPoint: .top,
                        endPoint: .bottom
                    )
                )
                .animation(.easeInOut(duration: 0.2), value: model.value)

            Text("\(model.value)%")
                .font(.system(size: 28, weight: .medium, design: .rounded))
                .foregroundColor(.primary)
                .contentTransition(.numericText())
                .animation(.spring(response: 0.25), value: model.value)

            HudProgressBar(value: Double(model.value) / 100.0)
                .frame(height: 6)
                .padding(.horizontal, 20)
                .animation(.spring(response: 0.3, dampingFraction: 0.8), value: model.value)
        }
        .frame(width: 200, height: 200)
        // macOS 26 Liquid Glass — 系统自动管理折射、反射和对比度
        // 使用 .continuous 连续贝塞尔曲线（Apple Squircle）
        .glassEffect(.regular, in: RoundedRectangle(cornerRadius: 36, style: .continuous))
        // 强制深色模式液态玻璃，确保在浅色壁纸下也能清晰可读
        .preferredColorScheme(.dark)
    }

    private var mainIcon: String {
        if model.type == .volume {
            if model.value <= 0 { return "speaker.slash.fill" }
            else if model.value <= 33 { return "speaker.wave.1.fill" }
            else if model.value <= 66 { return "speaker.wave.2.fill" }
            else { return "speaker.wave.3.fill" }
        } else {
            if model.value <= 0 { return "moon.fill" }
            else if model.value <= 25 { return "sun.min.fill" }
            else { return "sun.max.fill" }
        }
    }
}

// MARK: - BetterDisplay 风格紧凑横条 HUD

struct CompactHudView: View {

    @ObservedObject var model: HudDisplayModel

    var body: some View {
        VStack(spacing: 6) {
            // 第一行：显示器名称 + 百分比
            HStack {
                Text(model.displayName)
                    .font(.system(size: 12, weight: .medium))
                    .foregroundColor(.white)
                    .lineLimit(1)

                Spacer()

                Text("\(model.value)%")
                    .font(.system(size: 11, weight: .semibold, design: .rounded))
                    .foregroundColor(.white)
                    .contentTransition(.numericText())
                    .animation(.spring(response: 0.25), value: model.value)
                    .padding(.horizontal, 8)
                    .padding(.vertical, 2)
                    .background(
                        Capsule(style: .continuous)
                            .fill(Color.white.opacity(0.14))
                    )
            }

            // 第二行：小图标 + 进度条 + 大图标
            HStack(spacing: 10) {
                Image(systemName: model.type == .volume ? "speaker.fill" : "sun.min.fill")
                    .font(.system(size: 11, weight: .medium))
                    .foregroundColor(.white.opacity(0.8))

                HudProgressBar(value: Double(model.value) / 100.0)
                    .frame(height: 5)
                    .animation(.spring(response: 0.3, dampingFraction: 0.8), value: model.value)

                Image(systemName: model.type == .volume ? "speaker.wave.3.fill" : "sun.max.fill")
                    .font(.system(size: 13, weight: .medium))
                    .foregroundColor(.white.opacity(0.8))
            }
        }
        .padding(.horizontal, 20)
        .padding(.vertical, 12)
        .frame(width: 360, height: 70)
        // macOS 26 Liquid Glass — Capsule 贝塞尔曲线
        .glassEffect(.regular, in: Capsule(style: .continuous))
        // 强制深色模式液态玻璃
        .preferredColorScheme(.dark)
    }
}

// MARK: - 进度条组件

struct HudProgressBar: View {

    let value: Double

    var body: some View {
        GeometryReader { geometry in
            let width = geometry.size.width

            ZStack(alignment: .leading) {
                Capsule(style: .continuous)
                    .fill(.quaternary)

                Capsule(style: .continuous)
                    .fill(HudDesign.accentGradient)
                    .frame(width: max(0, width * CGFloat(value)))
            }
        }
    }
}
