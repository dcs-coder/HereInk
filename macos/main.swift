import AppKit
import ApplicationServices

// A passive panel only displays pinned annotations. The normal pen temporarily
// enables mouse input, while dual mode routes events directly to InkCanvas.
private final class DrawingPanel: NSPanel {
    private(set) lazy var canvas = InkCanvas(frame: NSRect(origin: .zero, size: frame.size))
    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { false }

    convenience init(on display: NSScreen) {
        self.init(contentRect: display.frame, styleMask: [.borderless],
                  backing: .buffered, defer: false)
        isOpaque = false
        backgroundColor = .clear
        hasShadow = false
        isReleasedWhenClosed = false
        hidesOnDeactivate = false
        isMovable = false
        ignoresMouseEvents = true
        acceptsMouseMovedEvents = true
        level = NSWindow.Level(rawValue: NSWindow.Level.mainMenu.rawValue - 1)
        collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary, .ignoresCycle]
        canvas.autoresizingMask = [.width, .height]
        contentView = canvas
        setFrame(display.frame, display: false)
    }

    func showPen(virtual: Bool) {
        // A fully clear window is hit-test transparent on some macOS releases.
        backgroundColor = virtual ? .clear : NSColor.black.withAlphaComponent(0.005)
        ignoresMouseEvents = virtual
        orderFrontRegardless()
    }

    func showPinnedOnly() {
        ignoresMouseEvents = true
        backgroundColor = .clear
        canvas.deactivate()
        makeFirstResponder(nil)
        if !canvas.hasInk { orderOut(nil) }
    }
}

@MainActor
private final class HereInkHost: NSObject, NSApplicationDelegate, NSMenuDelegate {
    private enum PenMode { case off, daily, dual }
    private var mode: PenMode = .off
    private var panels: [DrawingPanel] = []
    private var dual: DualPointer?
    private var previousApp: NSRunningApplication?
    private let preferences = UserDefaults.standard
    private var status: NSStatusItem!
    private let menu = NSMenu()
    private var dailyItem: NSMenuItem!
    private var dualItem: NSMenuItem!
    private var clearItem: NSMenuItem!
    private var undoItem: NSMenuItem!
    private var swapItem: NSMenuItem!
    private var permissionItem: NSMenuItem!
    private var choices: [(NSMenuItem, String, Double)] = []
    private var localMonitor: Any?
    private var globalMonitor: Any?
    private var hold: Timer?
    private var menuOpen = false

    func applicationDidFinishLaunching(_ notification: Notification) {
        status = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        menu.autoenablesItems = false
        menu.delegate = self
        dailyItem = item("开始绘画", #selector(toggleDaily))
        dualItem = item("开启双光标（实验）", #selector(toggleDual))
        undoItem = item("撤销上一笔", #selector(undoStroke))
        clearItem = item("清空所有屏幕的标注", #selector(clearInk))
        menu.addItem(.separator())
        swapItem = item("互换右键和中键", #selector(swapButtons))
        duration("长按 Control 切换画笔", "toggleSeconds", [0, 0.3, 0.6, 1, 1.5, 2])
        duration("按住左键固定标注", "fixSeconds", [0, 0.5, 1, 1.5, 2, 3, 5, 10])
        duration("长按打开图形圆盘", "holdSeconds", [0, 0.3, 0.6, 1, 1.5, 2, 3])
        duration("自动清除临时标注", "clearSeconds", [0, 1, 3, 5, 10, 30])
        permissionItem = item("如何启用全局快捷键…", #selector(explainPermissions))
        menu.addItem(.separator())
        SkydiveLink.shared.addMenuItems(to: menu)
        MacUpdater.shared.addMenuItems(to: menu)
        menu.addItem(.separator())
        item("使用说明", #selector(openHelp))
        item("退出圈这里", #selector(quit))
        status.menu = menu
        refreshMenu()
        installLocalMonitor()
        refreshGlobalMonitor()
        MacUpdater.shared.canPrompt = { [weak self] in
            guard let app = self else { return false }
            return app.mode == .off && !app.menuOpen && NSApp.modalWindow == nil &&
                !app.panels.contains(where: { $0.canvas.hasInk })
        }
        SkydiveLink.shared.configure(isDrawing: { [weak self] in
            guard let app = self else { return true }
            return app.mode != .off || app.menuOpen || NSApp.modalWindow != nil
        }, startDual: { [weak self] in
            guard let app = self, app.mode == .off, !app.menuOpen, NSApp.modalWindow == nil else { return false }
            return app.begin(.dual)
        }, stopDual: { [weak self] in
            guard let app = self, app.mode == .dual, app.dualPanel?.canvas.hasPendingGesture == false else { return }
            app.finish(manual: false, restoreFocus: false)
        })
        MacUpdater.shared.start()
    }

    @discardableResult
    private func item(_ title: String, _ action: Selector) -> NSMenuItem {
        let entry = NSMenuItem(title: title, action: action, keyEquivalent: "")
        entry.target = self
        menu.addItem(entry)
        return entry
    }

    private func duration(_ title: String, _ key: String, _ options: [Double]) {
        let root = NSMenuItem(title: title, action: nil, keyEquivalent: "")
        let submenu = NSMenu(title: title)
        for seconds in options {
            let label = seconds == 0 ? "关闭" : String(format: "%g 秒", seconds)
            let option = NSMenuItem(title: label, action: #selector(chooseDuration(_:)), keyEquivalent: "")
            option.target = self
            choices.append((option, key, seconds))
            submenu.addItem(option)
        }
        root.submenu = submenu
        menu.addItem(root)
    }

    @objc private func chooseDuration(_ sender: NSMenuItem) {
        guard let (_, key, seconds) = choices.first(where: { $0.0 === sender }) else { return }
        preferences.set(seconds, forKey: key)
        cancelHold()
        refreshGlobalMonitor()
        refreshMenu()
    }

    @objc private func swapButtons() {
        preferences.set(!preferences.bool(forKey: "swap"), forKey: "swap")
        refreshMenu()
    }

    private func refreshMenu() {
        let drawing = mode != .off
        let swap = preferences.bool(forKey: "swap")
        let name = mode == .dual ? "双光标" : (drawing ? "绘画中" : "圈这里")
        if let button = status.button {
            button.image = NSImage(systemSymbolName: drawing ? "pencil.tip.crop.circle.fill" : "pencil.tip.crop.circle",
                                   accessibilityDescription: "圈这里 · " + name)
            button.contentTintColor = drawing ? .systemRed : .labelColor
            if button.image == nil { button.title = "圈" }
            let hint = swap ? "右键清空，中键退出" : "中键清空，右键退出"
            button.toolTip = drawing ? "\(name) · \(hint) · Esc 取消或退出" : "圈这里 · 点按选择画笔"
        }
        dailyItem.title = mode == .daily ? "退出绘画    Esc" : (mode == .dual ? "切换到日常画笔" : "开始绘画")
        dualItem.title = mode == .dual ? "退出双光标    Esc" : "开启双光标（实验）"
        dualItem.state = mode == .dual ? .on : .off
        clearItem.isEnabled = drawing || panels.contains(where: { $0.canvas.hasInk })
        undoItem.isEnabled = drawing && !editingText
        swapItem.state = swap ? .on : .off
        swapItem.title = swap ? "互换按键    右键清空，中键退出" : "互换按键    中键清空，右键退出"
        for (entry, key, value) in choices {
            entry.state = preferences.double(forKey: key) == value ? .on : .off
        }
        permissionItem.isHidden = globalMonitor != nil
    }

    func menuWillOpen(_ menu: NSMenu) {
        menuOpen = true
        cancelHold()
        refreshGlobalMonitor()
        refreshMenu()
    }

    func menuDidClose(_ menu: NSMenu) { menuOpen = false }

    private var editingText: Bool { panels.contains(where: { $0.canvas.isEditingText }) }
    private var currentPanel: DrawingPanel? {
        if mode == .dual { return dualPanel }
        return panels.first(where: { $0.frame.contains(NSEvent.mouseLocation) }) ??
            (NSApp.keyWindow as? DrawingPanel) ?? panels.first
    }
    private weak var dualPanel: DrawingPanel?

    @objc private func toggleDaily() {
        if mode == .daily { finish(manual: true); return }
        if mode != .off { finish(manual: true, restoreFocus: false) }
        _ = begin(.daily)
    }

    @objc private func toggleDual() {
        if mode == .dual { finish(manual: true); return }
        if mode != .off { finish(manual: true, restoreFocus: false) }
        SkydiveLink.shared.userDidExitDual()
        if !begin(.dual) { explainPermissions() }
    }

    private func begin(_ requested: PenMode) -> Bool {
        guard mode == .off, NSApp.modalWindow == nil, !NSScreen.screens.isEmpty else { return false }
        if panels.isEmpty {
            panels = NSScreen.screens.map { screen in
                let panel = DrawingPanel(on: screen)
                panel.canvas.onExit = { [weak self] in self?.finish(manual: true) }
                return panel
            }
        }
        guard let active = currentPanel, let screen = active.screen ??
                NSScreen.screens.first(where: { $0.frame == active.frame }) else { return false }
        if let front = NSWorkspace.shared.frontmostApplication, front.processIdentifier != ProcessInfo.processInfo.processIdentifier {
            previousApp = front
        }
        mode = requested
        if requested == .dual {
            refreshGlobalMonitor()
            dualPanel = active
            active.showPen(virtual: true)
            let pointer = DualPointer(canvas: active.canvas, screen: screen, onExit: { [weak self] in
                guard let app = self, app.mode == .dual else { return }
                app.finish(manual: true)
            })
            dual = pointer
            guard pointer.start() else {
                finish(manual: false, restoreFocus: false)
                return false
            }
        } else {
            for panel in panels { panel.showPen(virtual: false) }
            NSApp.activate(ignoringOtherApps: true)
            active.makeKeyAndOrderFront(nil)
            active.makeFirstResponder(active.canvas)
        }
        refreshMenu()
        return true
    }

    private func finish(manual: Bool, restoreFocus: Bool = true) {
        guard mode != .off else { return }
        let wasDual = mode == .dual
        mode = .off
        cancelHold()
        dual?.stop()
        dual = nil
        dualPanel = nil
        if wasDual { refreshGlobalMonitor() }
        for panel in panels { panel.showPinnedOnly() }
        if wasDual && manual { SkydiveLink.shared.userDidExitDual() }
        refreshMenu()
        if restoreFocus, NSApp.isActive, let previous = previousApp, !previous.isTerminated {
            previous.activate(options: [])
        }
        if restoreFocus { previousApp = nil }
    }

    @objc private func clearInk() {
        for panel in panels {
            panel.canvas.clearAll()
            if mode == .off || (mode == .dual && panel !== dualPanel) { panel.orderOut(nil) }
        }
        refreshMenu()
    }

    @objc private func undoStroke() { currentPanel?.canvas.undoLast() }
    @objc private func quit() { NSApp.terminate(nil) }
    @objc private func openHelp() {
        if let url = Bundle.main.url(forResource: "使用说明", withExtension: "txt"), NSWorkspace.shared.open(url) { return }
        let alert = NSAlert()
        alert.messageText = "圈这里 · 使用说明"
        alert.informativeText = "从菜单栏选择「开始绘画」，拖动左键画线，双击写字。按住起点选择图形，画完按住不动直到变黄可固定。按 Esc 取消当前操作或退出绘画。"
        alert.runModal()
    }

    @objc private func explainPermissions() {
        let alert = NSAlert()
        alert.messageText = "允许全局快捷键和双光标"
        alert.informativeText = "全局长按 Control 和双光标可能需要「系统设置」中「隐私与安全性」下的「辅助功能」与「输入监控」权限。授权后请重新打开圈这里。无需授权也能从菜单栏手动开启日常画笔。"
        alert.runModal()
    }

    private var control = ControlGesture()

    private func cancelHold() {
        hold?.invalidate()
        hold = nil
    }

    private func observeGesture(_ event: NSEvent) {
        if event.type != .flagsChanged {
            // No global key contents are needed to distinguish combinations.
            cancelHold()
            return
        }
        let flags = event.modifierFlags
        let pressed = flags.contains(.control)
        let single = flags.intersection([.shift, .command, .option, .function]).isEmpty
        let start = control.change(pressed: pressed, unmodified: single,
                                   isControlKey: event.keyCode == 59 || event.keyCode == 62)
        cancelHold()
        let seconds = preferences.double(forKey: "toggleSeconds")
        guard start, seconds >= 0.25, seconds <= 10, canHoldControl else { return }
        hold = Timer.scheduledTimer(timeInterval: seconds, target: self, selector: #selector(heldControl(_:)),
                                    userInfo: nil, repeats: false)
    }

    @objc private func heldControl(_ timer: Timer) {
        guard hold === timer else { return }
        hold = nil
        guard canHoldControl else { return }
        let held = NSEvent.modifierFlags.intersection([.shift, .command, .control, .option, .function])
        if held == .control { toggleDaily() }
    }

    private var canHoldControl: Bool {
        mode != .dual && !menuOpen && !editingText && NSApp.modalWindow == nil &&
            NSEvent.pressedMouseButtons == 0 && !panels.contains(where: { $0.canvas.hasPendingGesture })
    }

    private let inputMask: NSEvent.EventTypeMask = [.flagsChanged, .keyDown, .leftMouseDown,
                                                   .rightMouseDown, .otherMouseDown, .scrollWheel]
    private func installLocalMonitor() {
        localMonitor = NSEvent.addLocalMonitorForEvents(matching: inputMask) { [weak self] event in
            guard let app = self else { return event }
            app.observeGesture(event)
            guard app.mode != .off, event.type == .keyDown, !app.menuOpen, NSApp.modalWindow == nil,
                  let panel = event.window as? DrawingPanel, !panel.canvas.isEditingText else { return event }
            if event.keyCode == 53 {
                if !event.isARepeat { panel.canvas.cancelOrExit() }
                return nil
            }
            let flags = event.modifierFlags.intersection([.command, .option, .shift, .control])
            if flags == .command && event.charactersIgnoringModifiers?.lowercased() == "z" {
                app.undoStroke()
                return nil
            }
            return event
        }
    }

    private func refreshGlobalMonitor() {
        // Preflight never requests an authorization prompt. Global events are
        // observed only; they always remain available to the foreground app.
        let needed = mode == .dual || preferences.double(forKey: "toggleSeconds") > 0
        let allowed = needed && (AXIsProcessTrusted() || CGPreflightListenEventAccess())
        if !allowed {
            if let monitor = globalMonitor { NSEvent.removeMonitor(monitor) }
            globalMonitor = nil
            control = ControlGesture()
            cancelHold()
            return
        }
        guard globalMonitor == nil else { return }
        globalMonitor = NSEvent.addGlobalMonitorForEvents(matching: inputMask) { [weak self] event in
            guard let app = self else { return }
            app.observeGesture(event)
            if app.mode == .dual && event.type == .keyDown && event.keyCode == 53 && !event.isARepeat {
                app.dualPanel?.canvas.cancelOrExit()
            }
        }
    }

    func applicationDidResignActive(_ notification: Notification) {
        cancelHold()
        if mode == .daily { finish(manual: true, restoreFocus: false) }
    }

    func applicationDidChangeScreenParameters(_ notification: Notification) {
        // Never keep an invisible input surface after a screen is disconnected.
        let screens = NSScreen.screens
        guard !panels.isEmpty, panels.count != screens.count ||
                panels.contains(where: { panel in !screens.contains(where: { $0.frame == panel.frame }) })
        else { return }
        cancelHold()
        finish(manual: true, restoreFocus: false)
        for panel in panels {
            panel.ignoresMouseEvents = true
            panel.orderOut(nil)
        }
        panels.removeAll()
    }

    func applicationWillTerminate(_ notification: Notification) {
        cancelHold()
        dual?.stop()
        if let local = localMonitor { NSEvent.removeMonitor(local) }
        if let global = globalMonitor { NSEvent.removeMonitor(global) }
        for panel in panels { panel.ignoresMouseEvents = true }
        NSStatusBar.system.removeStatusItem(status)
    }
}

// Only a fresh, unmodified Control press may arm the timer. Releasing
// another modifier while Control remains down must not start drawing.
private struct ControlGesture {
    private var down = false
    mutating func change(pressed: Bool, unmodified: Bool, isControlKey: Bool) -> Bool {
        let first = pressed && !down
        down = pressed
        return first && unmodified && isControlKey
    }
}

private let registration: [String: Any] = [
    "swap": false, "fixSeconds": 2.0, "holdSeconds": 0.6,
    "clearSeconds": 3.0, "toggleSeconds": 0.6
]

func verifyMacHost() -> Bool {
    var press = ControlGesture()
    let values = [(true, false, true, false), (true, true, false, false),
                  (false, true, true, false), (true, true, true, true),
                  (true, true, true, false), (false, true, true, false),
                  (true, true, true, true)]
    for (held, single, key, expected) in values {
        if press.change(pressed: held, unmodified: single, isControlKey: key) != expected { return false }
    }
    return (registration["swap"] as? Bool) == false &&
           (registration["holdSeconds"] as? Double) == 0.6 &&
           (registration["fixSeconds"] as? Double) == 2 &&
           (registration["clearSeconds"] as? Double) == 3 &&
           (registration["toggleSeconds"] as? Double) == 0.6
}

@main
struct HereInkLauncher {
    @MainActor static func main() {
        let app = NSApplication.shared
        app.setActivationPolicy(.accessory)
        UserDefaults.standard.register(defaults: registration)
        if CommandLine.arguments.contains("--self-test") { exit(runMacSelfTests()) }
        let host = HereInkHost()
        app.delegate = host
        withExtendedLifetime(host) { app.run() }
    }
}
