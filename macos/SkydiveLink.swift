import AppKit
import CoreAudio
import ServiceManagement

// No sample data, recording session or keyboard events are involved.
// A missing or ambiguous process identity is not evidence of Skydive use.
struct LinkGate {
    private(set) var automatic = false
    private var blocked = false

    mutating func manualExit() { automatic = false; blocked = true }
    mutating func step(requested: Bool, busy: Bool, start: () -> Bool, stop: () -> Void) {
        if !requested {
            let shouldStop = automatic
            automatic = false
            blocked = false
            if shouldStop { stop() }
            return
        }
        guard !blocked, !automatic, !busy else { return }
        blocked = true  // Don't retry a denied permission on every timer tick.
        automatic = start()
    }
}

final class SkydiveLink: NSObject {
    static let shared = SkydiveLink()
    private var gate = LinkGate()
    private var active: () -> Bool = { false }
    private var begin: () -> Bool = { false }
    private var end: () -> Void = {}
    private var timer: Timer?
    private let prefs = UserDefaults.standard
    private let modeKey = "skydiveTrigger"
    private let companion = "matchChatGPT"
    private var modes = [NSMenuItem]()
    private weak var login: NSMenuItem?
    private weak var includeChat: NSMenuItem?
    private var checking = false
    private var absentTicks = 0
    private var lastRequest = false

    func configure(isDrawing: @escaping () -> Bool, startDual: @escaping () -> Bool, stopDual: @escaping () -> Void) {
        active = isDrawing; begin = startDual; end = stopDual
        prefs.register(defaults: [modeKey: 1, companion: false])
        refresh()
        timer?.invalidate()
        let t = Timer(timeInterval: 1.5, repeats: true) { [weak self] _ in self?.poll() }
        t.tolerance = 0.25
        RunLoop.main.add(t, forMode: .common)
        timer = t
        poll()
    }
    func userDidExitDual() { gate.manualExit() }

    func addMenuItems(to menu: NSMenu) {
        prefs.register(defaults: [modeKey: 1, companion: false])
        let parent = menu.addItem(withTitle: "Skydive 联动", action: nil, keyEquivalent: "")
        let sub = NSMenu(title: "Skydive 联动")
        parent.submenu = sub
        modes.removeAll()
        for (index, name) in ["仅手动开启双光标", "使用麦克风时进入双光标", "Skydive 运行时进入双光标"].enumerated() {
            let i = sub.addItem(withTitle: name, action: #selector(selectMode(_:)), keyEquivalent: "")
            i.target = self; i.tag = index; modes.append(i)
        }
        sub.addItem(.separator())
        let chat = sub.addItem(withTitle: "也匹配 ChatGPT 主应用（含普通语音）", action: #selector(matchMain), keyEquivalent: "")
        chat.target = self; includeChat = chat
        let entry = sub.addItem(withTitle: "登录时在菜单栏待命", action: #selector(toggleLogin), keyEquivalent: "")
        entry.target = self; login = entry
        refresh()
    }
    private func refresh() {
        for item in modes { item.state = item.tag == prefs.integer(forKey: modeKey) ? .on : .off }
        includeChat?.state = prefs.bool(forKey: companion) ? .on : .off
        login?.state = SMAppService.mainApp.status == .enabled ? .on : .off
    }
    @objc private func selectMode(_ sender: NSMenuItem) {
        prefs.set(sender.tag, forKey: modeKey); refresh(); poll()
    }
    @objc private func matchMain() {
        prefs.set(!prefs.bool(forKey: companion), forKey: companion); refresh(); poll()
    }
    @objc private func toggleLogin() {
        do {
            let service = SMAppService.mainApp
            if service.status == .enabled { try service.unregister() }
            else if service.status == .requiresApproval { SMAppService.openSystemSettingsLoginItems() }
            else {
                try service.register()
                if service.status == .requiresApproval { SMAppService.openSystemSettingsLoginItems() }
            }
        } catch { NSAlert(error: error).runModal() }
        refresh()
    }

    static func matches(name: String, bundle: String, allowMain: Bool) -> Bool {
        let n = name.lowercased(), id = bundle.lowercased()
        if n == "skydive" || n == "skydive helper" || id == "com.openai.skydive" ||
            (id.hasPrefix("com.openai.") && id.split(separator: ".").contains("skydive")) { return true }
        return allowMain && (n == "chatgpt" || id == "com.openai.chat" || id == "com.openai.chatgpt")
    }

    @available(macOS 14.2, *)
    private static func microphoneUsers() -> Set<pid_t>? {
        let system = AudioObjectID(kAudioObjectSystemObject)
        var addr = AudioObjectPropertyAddress(mSelector: kAudioHardwarePropertyProcessObjectList,
            mScope: kAudioObjectPropertyScopeGlobal, mElement: kAudioObjectPropertyElementMain)
        var bytes: UInt32 = 0
        guard AudioObjectGetPropertyDataSize(system, &addr, 0, nil, &bytes) == noErr,
              bytes > 0, bytes <= 1024 * 1024 else { return nil }
        let stride = MemoryLayout<AudioObjectID>.stride
        guard Int(bytes) % stride == 0 else { return nil }
        var objects = [AudioObjectID](repeating: 0, count: Int(bytes) / stride)
        let status = objects.withUnsafeMutableBytes { buffer in
            AudioObjectGetPropertyData(system, &addr, 0, nil, &bytes, buffer.baseAddress!)
        }
        guard status == noErr else { return nil }
        var pids = Set<pid_t>()
        for object in objects.prefix(Int(bytes) / stride) {
            var running: UInt32 = 0, n = UInt32(MemoryLayout<UInt32>.size)
            addr.mSelector = kAudioProcessPropertyIsRunningInput
            guard AudioObjectGetPropertyData(object, &addr, 0, nil, &n, &running) == noErr, running != 0 else { continue }
            var pid: pid_t = 0
            addr.mSelector = kAudioProcessPropertyPID
            n = UInt32(MemoryLayout<pid_t>.size)
            if AudioObjectGetPropertyData(object, &addr, 0, nil, &n, &pid) == noErr && pid > 0 { pids.insert(pid) }
        }
        return pids
    }

    private func poll() {
        guard !checking else { return }
        let mode = prefs.integer(forKey: modeKey), allowMain = prefs.bool(forKey: companion)
        guard mode == 1 || mode == 2 else { accept(false, immediate: true); return }
        let ids = Set(NSWorkspace.shared.runningApplications.compactMap { app -> pid_t? in
            guard !app.isTerminated, Self.matches(name: app.localizedName ?? app.executableURL?.lastPathComponent ?? "",
                bundle: app.bundleIdentifier ?? "", allowMain: allowMain) else { return nil }
            return app.processIdentifier
        })
        if mode == 2 { accept(!ids.isEmpty); return }
        guard #available(macOS 14.2, *) else { accept(false); return }
        checking = true
        DispatchQueue.global(qos: .utility).async { [weak self] in
            let users = SkydiveLink.microphoneUsers()
            DispatchQueue.main.async {
                guard let self = self else { return }
                self.checking = false
                guard self.prefs.integer(forKey: self.modeKey) == mode,
                      self.prefs.bool(forKey: self.companion) == allowMain else { return }
                let requested = users?.contains { pid in
                    if ids.contains(pid) { return true }
                    guard let app = NSRunningApplication(processIdentifier: pid) else { return false }
                    return Self.matches(name: app.executableURL?.lastPathComponent ?? "",
                                        bundle: app.bundleIdentifier ?? "", allowMain: allowMain)
                } ?? false
                self.accept(requested)
            }
        }
    }
    private func accept(_ request: Bool, immediate: Bool = false) {
        if !request && lastRequest && !immediate && absentTicks < 1 { absentTicks += 1; return }
        absentTicks = 0; lastRequest = request
        // A callback may itself dismiss a cursor. Do not hold an exclusive access
        // to the live gate while calling the host.
        var state = gate
        state.step(requested: request, busy: active(), start: begin, stop: end)
        gate = state
    }
}
