//
//  PopoverContentView.swift
//  DisplayToolbox
//
//  核心职责：Popover 弹出面板的 SwiftUI 主界面。
//  设计风格：macOS 控制中心风格，深色毛玻璃背景，暖金色调强调色，
//  圆角卡片布局，流畅微动效。
//

import SwiftUI

// MARK: - 设计系统常量

/// 应用级别的设计令牌（Design Tokens）
private enum DesignTokens {

    // 颜色
    static let accentGradientStart = Color(hue: 0.10, saturation: 0.85, brightness: 0.95)
    static let accentGradientEnd = Color(hue: 0.06, saturation: 0.90, brightness: 0.85)
    static let cardBackground = Color.white.opacity(0.06)
    static let cardBorder = Color.white.opacity(0.08)
    static let textPrimary = Color.white
    static let textSecondary = Color.white.opacity(0.55)
    static let textTertiary = Color.white.opacity(0.35)
    static let sliderTrackBackground = Color.white.opacity(0.10)

    // 尺寸
    static let cardCornerRadius: CGFloat = 14
    static let innerCornerRadius: CGFloat = 10
    static let cardPadding: CGFloat = 14
    static let popoverWidth: CGFloat = 320
    static let sectionSpacing: CGFloat = 10
}

// MARK: - 主视图

struct PopoverContentView: View {

    @ObservedObject var viewModel: DisplayViewModel
    @ObservedObject private var settings = SettingsModel.shared
    @ObservedObject private var audioManager = AudioOutputManager.shared

    /// 打开设置窗口的回调（由 AppDelegate 注入）
    var onOpenSettings: (() -> Void)? = nil

    @State private var hoveredInputIndex: Int? = nil
    @State private var animatePulse: Bool = false

    var body: some View {
        VStack(spacing: 0) {
            // 顶部标题栏
            headerSection

            // 内容区域
            VStack(spacing: DesignTokens.sectionSpacing) {
                // 亮度控制区
                brightnessSection

                // 音量控制区
                volumeSection

                // 拦截器状态
                interceptorStatusSection
            }
            .padding(.horizontal, 16)
            .padding(.top, 6)
            .padding(.bottom, 16)

            // 底部状态栏
            footerSection
        }
        .frame(width: DesignTokens.popoverWidth)
        .background(Color.clear)
        // 强制 SwiftUI 色彩方案为深色，影响所有子视图的系统颜色
        .preferredColorScheme(.dark)
        .onAppear {
            viewModel.refreshDisplays()
            viewModel.startPeriodicRefresh()
        }
        .onDisappear {
            viewModel.stopPeriodicRefresh()
        }
    }

    // MARK: - 顶部标题栏

    private var headerSection: some View {
        HStack(spacing: 10) {
            // 应用图标（带渐变光晕效果）
            ZStack {
                Circle()
                    .fill(
                        LinearGradient(
                            colors: [
                                DesignTokens.accentGradientStart,
                                DesignTokens.accentGradientEnd,
                            ],
                            startPoint: .topLeading,
                            endPoint: .bottomTrailing
                        )
                    )
                    .frame(width: 32, height: 32)
                    .shadow(
                        color: DesignTokens.accentGradientStart.opacity(0.4),
                        radius: animatePulse ? 10 : 6
                    )

                Image(systemName: "sun.max.fill")
                    .font(.system(size: 15, weight: .semibold))
                    .foregroundColor(.white)
            }
            .onAppear {
                withAnimation(.easeInOut(duration: 2.0).repeatForever(autoreverses: true)) {
                    animatePulse = true
                }
            }

            VStack(alignment: .leading, spacing: 1) {
                Text("Lumina")
                    .font(.system(size: 13, weight: .semibold, design: .rounded))
                    .foregroundColor(DesignTokens.textPrimary)

                let currentName = viewModel.displays.first(where: { $0.id == viewModel.activeDisplayId })?.name ?? "未知显示器"
                Text("多媒体外设控制中心 • \(currentName)")
                    .font(.system(size: 10, weight: .regular))
                    .foregroundColor(DesignTokens.textSecondary)
            }

            Spacer()

            // 设置按钮
            Button(action: {
                onOpenSettings?()
            }) {
                Image(systemName: "gearshape")
                    .font(.system(size: 11, weight: .medium))
                    .foregroundColor(DesignTokens.textSecondary)
                    .frame(width: 22, height: 22)
                    .background(DesignTokens.cardBackground)
                    .clipShape(Circle())
            }
            .buttonStyle(.plain)
            .focusable(false)
            .help("打开设置")
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 12)
    }

    // MARK: - 亮度控制区

    private var brightnessSection: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                sectionHeader(icon: "sun.max.fill", title: "亮度")
                Spacer()
                Button(action: {
                    withAnimation(.spring(response: 0.2)) {
                        settings.syncAllDisplaysBrightness.toggle()
                    }
                }) {
                    HStack(spacing: 4) {
                        Image(systemName: settings.syncAllDisplaysBrightness ? "link" : "display")
                            .font(.system(size: 9, weight: .semibold))
                        Text(settings.syncAllDisplaysBrightness ? "双屏同步" : "单屏控制")
                            .font(.system(size: 10, weight: .medium))
                    }
                    .foregroundColor(
                        settings.syncAllDisplaysBrightness
                        ? DesignTokens.accentGradientStart
                        : DesignTokens.textTertiary
                    )
                    .padding(.horizontal, 7)
                    .padding(.vertical, 3)
                    .background(
                        settings.syncAllDisplaysBrightness
                        ? DesignTokens.accentGradientStart.opacity(0.15)
                        : DesignTokens.cardBackground
                    )
                    .cornerRadius(5)
                }
                .buttonStyle(.plain)
                .focusable(false)
                .help("点击切换是否同步调节所有显示器（亮度与信号源）")
            }

            let displayId = viewModel.activeDisplayId
            let currentBrightness = viewModel.displays.first(where: { $0.id == displayId })?.brightness ?? 50

            VStack(spacing: 12) {
                // 亮度数值显示
                HStack(alignment: .firstTextBaseline, spacing: 2) {
                    Text("\(currentBrightness)")
                        .font(.system(size: 36, weight: .thin, design: .rounded))
                        .foregroundColor(DesignTokens.textPrimary)
                        .contentTransition(.numericText())
                        .animation(.spring(response: 0.3), value: currentBrightness)

                    Text("%")
                        .font(.system(size: 16, weight: .light, design: .rounded))
                        .foregroundColor(DesignTokens.textSecondary)
                }

                // 自定义滑块
                HStack(spacing: 12) {
                    // 减少按钮
                    Button(action: {
                        withAnimation(.spring(response: 0.2)) {
                            viewModel.decreaseBrightness(for: displayId)
                        }
                    }) {
                        Image(systemName: "sun.min")
                            .font(.system(size: 12, weight: .medium))
                            .foregroundColor(DesignTokens.textSecondary)
                            .frame(width: 30, height: 30)
                            .background(DesignTokens.cardBackground)
                            .clipShape(Circle())
                    }
                    .buttonStyle(.plain)
                    .focusable(false)

                    // 渐变滑条
                    CustomBrightnessSlider(
                        value: Binding(
                            get: { Double(currentBrightness) },
                            set: { newVal in
                                let step = 5.0
                                let rounded = Int((newVal / step).rounded()) * Int(step)
                                let clamped = max(0, min(100, rounded))
                                withAnimation(.spring(response: 0.15)) {
                                    viewModel.setBrightness(clamped, for: displayId)
                                }
                            }
                        ),
                        range: 0...100
                    )

                    // 增加按钮
                    Button(action: {
                        withAnimation(.spring(response: 0.2)) {
                            viewModel.increaseBrightness(for: displayId)
                        }
                    }) {
                        Image(systemName: "sun.max.fill")
                            .font(.system(size: 12, weight: .medium))
                            .foregroundColor(DesignTokens.accentGradientStart)
                            .frame(width: 30, height: 30)
                            .background(DesignTokens.accentGradientStart.opacity(0.12))
                            .clipShape(Circle())
                    }
                    .buttonStyle(.plain)
                    .focusable(false)
                }
            }
            .padding(DesignTokens.cardPadding)
            .background(
                RoundedRectangle(cornerRadius: DesignTokens.cardCornerRadius)
                    .fill(DesignTokens.cardBackground)
                    .overlay(
                        RoundedRectangle(cornerRadius: DesignTokens.cardCornerRadius)
                            .strokeBorder(DesignTokens.cardBorder, lineWidth: 1)
                    )
            )
        }
    }

    // MARK: - 音量控制区

    private var volumeSection: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                sectionHeader(icon: "speaker.wave.2.fill", title: "音量")
                Spacer()
                Menu {
                    Section("系统音频输出设备") {
                        ForEach(audioManager.outputDevices) { device in
                            Button(action: {
                                audioManager.setDefaultOutputDevice(deviceID: device.id)
                            }) {
                                HStack {
                                    if audioManager.currentOutputDevice?.id == device.id {
                                        Image(systemName: "checkmark")
                                    }
                                    Text("\(device.name) (\(device.transportDescription))")
                                }
                            }
                        }
                    }
                    Divider()
                    Button(action: {
                        settings.autoDetectAudioOutput.toggle()
                    }) {
                        HStack {
                            if settings.autoDetectAudioOutput {
                                Image(systemName: "checkmark")
                            }
                            Text("自动跟随音频输出切换")
                        }
                    }
                } label: {
                    HStack(spacing: 4) {
                        if let activeDev = audioManager.currentOutputDevice {
                            Text("\(viewModel.audioTargetName) · \(activeDev.name)")
                                .lineLimit(1)
                                .truncationMode(.tail)
                        } else {
                            Text(viewModel.audioTargetName)
                        }
                        Image(systemName: "chevron.up.chevron.down")
                            .font(.system(size: 8, weight: .semibold))
                    }
                    .font(.system(size: 10, weight: .medium))
                    .foregroundColor(DesignTokens.textSecondary)
                    .padding(.horizontal, 7)
                    .padding(.vertical, 3)
                    .background(DesignTokens.cardBackground)
                    .cornerRadius(5)
                    .frame(maxWidth: 195, alignment: .trailing)
                }
                .menuStyle(.borderlessButton)
                .fixedSize()
                .focusable(false)
                .help("点击切换系统音频输出设备")
            }

            let displayId = viewModel.activeDisplayId
            let currentVolume = viewModel.targetAudioVolume

            VStack(spacing: 12) {
                // 音量数值显示
                HStack(alignment: .firstTextBaseline, spacing: 2) {
                    Text("\(currentVolume)")
                        .font(.system(size: 36, weight: .thin, design: .rounded))
                        .foregroundColor(DesignTokens.textPrimary)
                        .contentTransition(.numericText())
                        .animation(.spring(response: 0.3), value: currentVolume)

                    Text("%")
                        .font(.system(size: 16, weight: .light, design: .rounded))
                        .foregroundColor(DesignTokens.textSecondary)
                }

                // 自定义滑块
                HStack(spacing: 12) {
                    // 减少按钮
                    Button(action: {
                        withAnimation(.spring(response: 0.2)) {
                            viewModel.decreaseVolume(for: displayId)
                        }
                    }) {
                        Image(systemName: "speaker.wave.1.fill")
                            .font(.system(size: 12, weight: .medium))
                            .foregroundColor(DesignTokens.textSecondary)
                            .frame(width: 30, height: 30)
                            .background(DesignTokens.cardBackground)
                            .clipShape(Circle())
                    }
                    .buttonStyle(.plain)
                    .focusable(false)

                    // 渐变滑条
                    CustomBrightnessSlider(
                        value: Binding(
                            get: { Double(currentVolume) },
                            set: { newVal in
                                let step = 5.0
                                let rounded = Int((newVal / step).rounded()) * Int(step)
                                let clamped = max(0, min(100, rounded))
                                withAnimation(.spring(response: 0.15)) {
                                    viewModel.setVolume(clamped, for: displayId)
                                }
                            }
                        ),
                        range: 0...100
                    )

                    // 增加按钮
                    Button(action: {
                        withAnimation(.spring(response: 0.2)) {
                            viewModel.increaseVolume(for: displayId)
                        }
                    }) {
                        Image(systemName: "speaker.wave.3.fill")
                            .font(.system(size: 12, weight: .medium))
                            .foregroundColor(DesignTokens.accentGradientStart)
                            .frame(width: 30, height: 30)
                            .background(DesignTokens.accentGradientStart.opacity(0.12))
                            .clipShape(Circle())
                    }
                    .buttonStyle(.plain)
                    .focusable(false)
                }
            }
            .padding(DesignTokens.cardPadding)
            .background(
                RoundedRectangle(cornerRadius: DesignTokens.cardCornerRadius)
                    .fill(DesignTokens.cardBackground)
                    .overlay(
                        RoundedRectangle(cornerRadius: DesignTokens.cardCornerRadius)
                            .strokeBorder(DesignTokens.cardBorder, lineWidth: 1)
                    )
            )
        }
    }

    // MARK: - 状态栏

    private var interceptorStatusSection: some View {
        HStack(spacing: 8) {
            // 运行状态指示灯
            Circle()
                .fill(
                    viewModel.isInterceptorActive
                    ? Color.green
                    : Color.red.opacity(0.7)
                )
                .frame(width: 6, height: 6)
                .shadow(
                    color: viewModel.isInterceptorActive
                    ? Color.green.opacity(0.4)
                    : Color.red.opacity(0.3),
                    radius: 3
                )

            Text(
                viewModel.isInterceptorActive
                ? "运行中"
                : "未运行"
            )
            .font(.system(size: 10, weight: .medium))
            .foregroundColor(DesignTokens.textTertiary)

            Spacer()

            Text("v\(Bundle.main.fullVersionString)")
                .font(.system(size: 9, weight: .regular, design: .monospaced))
                .foregroundColor(DesignTokens.textTertiary)
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 8)
    }

    // MARK: - 底部状态栏

    private var footerSection: some View {
        EmptyView()
    }

    // MARK: - 辅助组件

    private func sectionHeader(icon: String, title: String) -> some View {
        HStack(spacing: 6) {
            Image(systemName: icon)
                .font(.system(size: 10, weight: .semibold))
                .foregroundColor(DesignTokens.accentGradientStart)

            Text(title)
                .font(.system(size: 11, weight: .semibold))
                .foregroundColor(DesignTokens.textSecondary)
                .textCase(.uppercase)
                .tracking(1.2)
        }
    }
}

// MARK: - 自定义亮度滑块

struct CustomBrightnessSlider: View {

    @Binding var value: Double

    let range: ClosedRange<Double>

    @State private var isDragging: Bool = false

    var body: some View {
        GeometryReader { geometry in
            let totalWidth = geometry.size.width
            let fraction = (value - range.lowerBound) / (range.upperBound - range.lowerBound)
            let thumbX = totalWidth * CGFloat(fraction)

            ZStack(alignment: .leading) {
                // 背景轨道
                Capsule()
                    .fill(DesignTokens.sliderTrackBackground)
                    .frame(height: 6)

                // 填充轨道（渐变）
                Capsule()
                    .fill(
                        LinearGradient(
                            colors: [
                                DesignTokens.accentGradientEnd,
                                DesignTokens.accentGradientStart,
                            ],
                            startPoint: .leading,
                            endPoint: .trailing
                        )
                    )
                    .frame(width: max(0, thumbX), height: 6)

                // 拖拽手柄
                Circle()
                    .fill(Color.white)
                    .frame(width: isDragging ? 18 : 14, height: isDragging ? 18 : 14)
                    .shadow(color: Color.black.opacity(0.3), radius: 3, y: 1)
                    .offset(x: max(0, min(thumbX - 7, totalWidth - 14)))
                    .animation(.spring(response: 0.2), value: isDragging)
            }
            .frame(height: 20)
            .contentShape(Rectangle())
            .gesture(
                DragGesture(minimumDistance: 0)
                    .onChanged { drag in
                        isDragging = true
                        let fraction = max(0, min(1, drag.location.x / totalWidth))
                        let newValue = range.lowerBound + Double(fraction) * (range.upperBound - range.lowerBound)
                        value = newValue.clamped(to: range)
                    }
                    .onEnded { _ in
                        isDragging = false
                    }
            )
        }
        .frame(height: 20)
    }
}

// MARK: - 亮度圆弧指示器（小组件）

struct BrightnessArcIndicator: View {

    let brightness: Int

    private var fraction: Double {
        Double(brightness) / 100.0
    }

    var body: some View {
        ZStack {
            // 背景圆弧
            Circle()
                .trim(from: 0.0, to: 0.75)
                .stroke(
                    Color.white.opacity(0.08),
                    style: StrokeStyle(lineWidth: 3, lineCap: .round)
                )
                .rotationEffect(.degrees(135))

            // 填充圆弧
            Circle()
                .trim(from: 0.0, to: 0.75 * fraction)
                .stroke(
                    LinearGradient(
                        colors: [
                            DesignTokens.accentGradientEnd,
                            DesignTokens.accentGradientStart,
                        ],
                        startPoint: .leading,
                        endPoint: .trailing
                    ),
                    style: StrokeStyle(lineWidth: 3, lineCap: .round)
                )
                .rotationEffect(.degrees(135))
                .animation(.spring(response: 0.4), value: brightness)

            // 中心数字
            Text("\(brightness)")
                .font(.system(size: 10, weight: .semibold, design: .rounded))
                .foregroundColor(DesignTokens.textPrimary)
        }
    }
}

// MARK: - NSVisualEffectView 桥接

struct VisualEffectBackground: NSViewRepresentable {

    let material: NSVisualEffectView.Material
    let blendingMode: NSVisualEffectView.BlendingMode

    func makeNSView(context: Context) -> NSVisualEffectView {
        let view = NSVisualEffectView()
        view.material = material
        view.blendingMode = blendingMode
        view.state = .active
        view.wantsLayer = true
        // 强制深色外观，防止在浅色模式下变成浅色毛玻璃
        view.appearance = NSAppearance(named: .darkAqua)
        return view
    }

    func updateNSView(_ nsView: NSVisualEffectView, context: Context) {
        nsView.material = material
        nsView.blendingMode = blendingMode
    }
}

// MARK: - Double 扩展

private extension Double {

    func clamped(to range: ClosedRange<Double>) -> Double {
        return min(max(self, range.lowerBound), range.upperBound)
    }
}
