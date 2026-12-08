//
//  AudioOutputManager.swift
//  DisplayToolbox
//
//  核心职责：基于 CoreAudio 实时枚举与监听 macOS 默认音频输出设备，
//  支持一键切换系统默认输出设备，并在开启“自动检测”时根据当前输出设备类型
//  自动将音量控制目标切换至 Cary Audio / 外接显示器 DDC / Mac 系统硬件。
//

import Foundation
import CoreAudio
import AudioToolbox
import Combine

/// 系统音频输出设备模型
struct AudioOutputDevice: Identifiable, Hashable {
    let id: AudioDeviceID
    let uid: String
    let name: String
    let transportType: UInt32
    let canControlSystemVolume: Bool

    /// 是否为显示器音频（DisplayPort / HDMI）
    var isDisplayAudio: Bool {
        return transportType == kAudioDeviceTransportTypeDisplayPort
            || transportType == kAudioDeviceTransportTypeHDMI
    }

    /// 传输类型的可读描述
    var transportDescription: String {
        switch transportType {
        case kAudioDeviceTransportTypeBuiltIn:
            return "内建"
        case kAudioDeviceTransportTypeUSB:
            return "USB"
        case kAudioDeviceTransportTypeBluetooth, kAudioDeviceTransportTypeBluetoothLE:
            return "蓝牙"
        case kAudioDeviceTransportTypeDisplayPort:
            return "DisplayPort"
        case kAudioDeviceTransportTypeHDMI:
            return "HDMI"
        case kAudioDeviceTransportTypeAirPlay:
            return "AirPlay"
        case kAudioDeviceTransportTypeVirtual:
            return "虚拟"
        default:
            return "音频设备"
        }
    }
}

class AudioOutputManager: ObservableObject {

    static let shared = AudioOutputManager()

    /// 当前所有可用的音频输出设备
    @Published private(set) var outputDevices: [AudioOutputDevice] = []

    /// 当前系统默认的音频输出设备
    @Published private(set) var currentOutputDevice: AudioOutputDevice? = nil

    /// 当自动检测到设备切换并更新了控制目标后的回调
    var onTargetAutoSwitched: ((Int, AudioOutputDevice) -> Void)?

    private let log = ShanghaiLogger.shared
    private let queue = DispatchQueue(label: "com.lumina.audiooutputmanager", qos: .userInitiated)
    private var isMonitoring = false

    private var defaultDeviceListenerBlock: AudioObjectPropertyListenerBlock?
    private var devicesListListenerBlock: AudioObjectPropertyListenerBlock?

    private init() {}

    // MARK: - 启动与停止监听

    func startMonitoring() {
        guard !isMonitoring else { return }
        isMonitoring = true

        // 监听默认输出设备变更
        var defaultAddress = AudioObjectPropertyAddress(
            mSelector: kAudioHardwarePropertyDefaultOutputDevice,
            mScope: kAudioObjectPropertyScopeGlobal,
            mElement: kAudioObjectPropertyElementMain
        )

        let defaultBlock: AudioObjectPropertyListenerBlock = { [weak self] _, _ in
            self?.queue.async {
                self?.refreshAndEvaluate(reason: "默认音频输出设备变更")
            }
        }
        self.defaultDeviceListenerBlock = defaultBlock

        AudioObjectAddPropertyListenerBlock(
            AudioObjectID(kAudioObjectSystemObject),
            &defaultAddress,
            queue,
            defaultBlock
        )

        // 监听音频设备列表插拔变更
        var devicesAddress = AudioObjectPropertyAddress(
            mSelector: kAudioHardwarePropertyDevices,
            mScope: kAudioObjectPropertyScopeGlobal,
            mElement: kAudioObjectPropertyElementMain
        )

        let devicesBlock: AudioObjectPropertyListenerBlock = { [weak self] _, _ in
            self?.queue.async {
                self?.refreshAndEvaluate(reason: "音频设备列表变化")
            }
        }
        self.devicesListListenerBlock = devicesBlock

        AudioObjectAddPropertyListenerBlock(
            AudioObjectID(kAudioObjectSystemObject),
            &devicesAddress,
            queue,
            devicesBlock
        )

        // 启动时立即扫描一次
        queue.async { [weak self] in
            self?.refreshAndEvaluate(reason: "启动初始化扫描")
        }

        log.info("AudioOutputManager 已启动 CoreAudio 输出设备监听。")
    }

    func stopMonitoring() {
        guard isMonitoring else { return }
        isMonitoring = false

        if let defaultBlock = defaultDeviceListenerBlock {
            var defaultAddress = AudioObjectPropertyAddress(
                mSelector: kAudioHardwarePropertyDefaultOutputDevice,
                mScope: kAudioObjectPropertyScopeGlobal,
                mElement: kAudioObjectPropertyElementMain
            )
            AudioObjectRemovePropertyListenerBlock(
                AudioObjectID(kAudioObjectSystemObject),
                &defaultAddress,
                queue,
                defaultBlock
            )
        }

        if let devicesBlock = devicesListListenerBlock {
            var devicesAddress = AudioObjectPropertyAddress(
                mSelector: kAudioHardwarePropertyDevices,
                mScope: kAudioObjectPropertyScopeGlobal,
                mElement: kAudioObjectPropertyElementMain
            )
            AudioObjectRemovePropertyListenerBlock(
                AudioObjectID(kAudioObjectSystemObject),
                &devicesAddress,
                queue,
                devicesBlock
            )
        }
    }

    // MARK: - 公开操作

    /// 主动刷新设备列表并评估是否需要自动切换目标
    func refreshNow() {
        queue.async { [weak self] in
            self?.refreshAndEvaluate(reason: "手动/配置变更触发刷新")
        }
    }

    /// 切换 macOS 系统默认音频输出设备
    func setDefaultOutputDevice(deviceID: AudioDeviceID) {
        queue.async { [weak self] in
            guard let self = self else { return }
            var targetId = deviceID
            var address = AudioObjectPropertyAddress(
                mSelector: kAudioHardwarePropertyDefaultOutputDevice,
                mScope: kAudioObjectPropertyScopeGlobal,
                mElement: kAudioObjectPropertyElementMain
            )

            let size = UInt32(MemoryLayout<AudioDeviceID>.size)
            let status = AudioObjectSetPropertyData(
                AudioObjectID(kAudioObjectSystemObject),
                &address,
                0,
                nil,
                size,
                &targetId
            )

            if status == noErr {
                self.log.info("已切换系统默认音频输出设备 ID: \(deviceID)")
                // CoreAudio 监听器通常会自动触发，这里也兜底刷新一次
                self.refreshAndEvaluate(reason: "用户手动切换音频输出")
            } else {
                self.log.error("切换系统默认音频输出设备失败，OSStatus: \(status)")
            }
        }
    }

    // MARK: - 内部枚举与智能路由

    private func refreshAndEvaluate(reason: String) {
        let devices = fetchOutputDevices()
        let defaultId = fetchDefaultOutputDeviceID()
        let current = devices.first(where: { $0.id == defaultId })

        DispatchQueue.main.async {
            self.outputDevices = devices
            self.currentOutputDevice = current

            guard let activeDevice = current else { return }
            self.log.info("音频输出检测 [\(reason)]: 当前设备=\"\(activeDevice.name)\" (传输:\(activeDevice.transportDescription), 可调系统音量:\(activeDevice.canControlSystemVolume))")

            if SettingsModel.shared.autoDetectAudioOutput {
                self.applyAutoTarget(for: activeDevice)
            }
        }
    }

    /// 根据当前默认音频输出设备自动切换音量控制目标
    private func applyAutoTarget(for device: AudioOutputDevice) {
        let settings = SettingsModel.shared
        let newTarget: Int

        if isCaryAudioMatchedDevice(device) && !settings.caryAudioIP.trimmingCharacters(in: .whitespaces).isEmpty {
            newTarget = 3 // Cary Audio 网络播放器
        } else if device.isDisplayAudio || !device.canControlSystemVolume {
            newTarget = 0 // 外接显示器 (DDC)
        } else {
            newTarget = 1 // Mac 系统自带硬件
        }

        if settings.volumeControlTarget != newTarget {
            log.info("自动切换音量控制目标: \(settings.volumeControlTarget) → \(newTarget) (匹配设备: \(device.name))")
            settings.volumeControlTarget = newTarget
        }
        onTargetAutoSwitched?(newTarget, device)
    }

    /// 判断当前音频设备是否匹配用户的 Cary Audio 关联输出设备
    private func isCaryAudioMatchedDevice(_ device: AudioOutputDevice) -> Bool {
        let configuredName = SettingsModel.shared.caryAudioOutputDeviceName.trimmingCharacters(in: .whitespacesAndNewlines)
        let devNameLower = device.name.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()

        if !configuredName.isEmpty {
            let targetLower = configuredName.lowercased()
            return devNameLower == targetLower || devNameLower.contains(targetLower)
        }

        // 未手动指定关联设备时，内置常见关联关键词匹配
        let defaultKeywords = ["cary", "aios", "smsl"]
        return defaultKeywords.contains(where: { devNameLower.contains($0) })
    }

    // MARK: - CoreAudio 底层查询

    private func fetchDefaultOutputDeviceID() -> AudioDeviceID {
        var address = AudioObjectPropertyAddress(
            mSelector: kAudioHardwarePropertyDefaultOutputDevice,
            mScope: kAudioObjectPropertyScopeGlobal,
            mElement: kAudioObjectPropertyElementMain
        )
        var deviceId: AudioDeviceID = 0
        var size = UInt32(MemoryLayout<AudioDeviceID>.size)
        let status = AudioObjectGetPropertyData(
            AudioObjectID(kAudioObjectSystemObject),
            &address,
            0,
            nil,
            &size,
            &deviceId
        )
        return status == noErr ? deviceId : 0
    }

    private func fetchOutputDevices() -> [AudioOutputDevice] {
        var address = AudioObjectPropertyAddress(
            mSelector: kAudioHardwarePropertyDevices,
            mScope: kAudioObjectPropertyScopeGlobal,
            mElement: kAudioObjectPropertyElementMain
        )
        var dataSize: UInt32 = 0
        guard AudioObjectGetPropertyDataSize(AudioObjectID(kAudioObjectSystemObject), &address, 0, nil, &dataSize) == noErr,
              dataSize > 0 else {
            return []
        }

        let count = Int(dataSize) / MemoryLayout<AudioDeviceID>.size
        var deviceIds = [AudioDeviceID](repeating: 0, count: count)
        guard AudioObjectGetPropertyData(AudioObjectID(kAudioObjectSystemObject), &address, 0, nil, &dataSize, &deviceIds) == noErr else {
            return []
        }

        var result: [AudioOutputDevice] = []
        for devId in deviceIds {
            // 仅保留包含输出流（Output Stream）的设备
            var streamAddress = AudioObjectPropertyAddress(
                mSelector: kAudioDevicePropertyStreams,
                mScope: kAudioDevicePropertyScopeOutput,
                mElement: kAudioObjectPropertyElementMain
            )
            var streamSize: UInt32 = 0
            guard AudioObjectGetPropertyDataSize(devId, &streamAddress, 0, nil, &streamSize) == noErr,
                  streamSize > 0 else {
                continue
            }

            let name = fetchStringProperty(deviceId: devId, selector: kAudioDevicePropertyDeviceNameCFString) ?? "未知设备"
            let uid = fetchStringProperty(deviceId: devId, selector: kAudioDevicePropertyDeviceUID) ?? "\(devId)"
            let transport = fetchUInt32Property(deviceId: devId, selector: kAudioDevicePropertyTransportType)
            let canControlVol = checkVirtualMainVolumeSettable(deviceId: devId)

            result.append(AudioOutputDevice(
                id: devId,
                uid: uid,
                name: name.trimmingCharacters(in: .whitespaces),
                transportType: transport,
                canControlSystemVolume: canControlVol
            ))
        }
        return result
    }

    private func fetchStringProperty(deviceId: AudioDeviceID, selector: AudioObjectPropertySelector) -> String? {
        var address = AudioObjectPropertyAddress(
            mSelector: selector,
            mScope: kAudioObjectPropertyScopeGlobal,
            mElement: kAudioObjectPropertyElementMain
        )
        var cfStr: Unmanaged<CFString>?
        var size = UInt32(MemoryLayout<Unmanaged<CFString>?>.size)
        let status = AudioObjectGetPropertyData(deviceId, &address, 0, nil, &size, &cfStr)
        guard status == noErr, let retained = cfStr?.takeRetainedValue() else { return nil }
        return retained as String
    }

    private func fetchUInt32Property(deviceId: AudioDeviceID, selector: AudioObjectPropertySelector) -> UInt32 {
        var address = AudioObjectPropertyAddress(
            mSelector: selector,
            mScope: kAudioObjectPropertyScopeGlobal,
            mElement: kAudioObjectPropertyElementMain
        )
        var value: UInt32 = 0
        var size = UInt32(MemoryLayout<UInt32>.size)
        let status = AudioObjectGetPropertyData(deviceId, &address, 0, nil, &size, &value)
        return status == noErr ? value : 0
    }

    private func checkVirtualMainVolumeSettable(deviceId: AudioDeviceID) -> Bool {
        var address = AudioObjectPropertyAddress(
            mSelector: kAudioHardwareServiceDeviceProperty_VirtualMainVolume,
            mScope: kAudioDevicePropertyScopeOutput,
            mElement: kAudioObjectPropertyElementMain
        )
        guard AudioObjectHasProperty(deviceId, &address) else { return false }
        var isSettable: DarwinBoolean = false
        let status = AudioObjectIsPropertySettable(deviceId, &address, &isSettable)
        return status == noErr && isSettable.boolValue
    }
}
