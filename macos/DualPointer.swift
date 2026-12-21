import AppKit
import ApplicationServices

// The tap, its watchdog, and the drawing view run on the main run loop.
// The tap callback only classifies mouse events and queues short-lived deltas.
// No keyboard events, window-server pointer warps, or synthetic system input.
private final class InkMouseTap {
    enum Kind { case motion, drag, down, up, right, middle }
    struct Sample {
        let kind: Kind
        let dx, dy: Int64
        let time: TimeInterval
    }

    private var port: CFMachPort?
    private var source: CFRunLoopSource?
    private var timer: DispatchSourceTimer?
    private var active = false
    private var lastInput = 0.0
    private var left = false, right = false, middle = false
    private var pending: [Sample] = []
    var consume: (@MainActor ([Sample]) -> Void)?
    var expired: (@MainActor () -> Void)?

    func start() -> Bool {
        guard port == nil, AXIsProcessTrusted() else { return false }
        let types: [CGEventType] = [.mouseMoved, .leftMouseDragged, .rightMouseDragged,
            .otherMouseDragged, .leftMouseDown, .leftMouseUp, .rightMouseDown,
            .rightMouseUp, .otherMouseDown, .otherMouseUp, .scrollWheel]
        let mask = types.reduce(CGEventMask(0)) { $0 | (CGEventMask(1) << $1.rawValue) }
        guard let tap = CGEvent.tapCreate(tap: .cgSessionEventTap, place: .headInsertEventTap,
            options: .defaultTap, eventsOfInterest: mask, callback: { _, type, event, context in
                guard let context = context else { return Unmanaged.passUnretained(event) }
                let input = Unmanaged<InkMouseTap>.fromOpaque(context).takeUnretainedValue()
                return input.route(type, event) ? nil : Unmanaged.passUnretained(event)
            }, userInfo: Unmanaged.passUnretained(self).toOpaque()) else { return false }
        guard let runSource = CFMachPortCreateRunLoopSource(nil, tap, 0) else {
            CFMachPortInvalidate(tap)
            return false
        }
        port = tap
        source = runSource
        CFRunLoopAddSource(CFRunLoopGetMain(), runSource, .commonModes)
        CGEvent.tapEnable(tap: tap, enable: true)
        guard CGEvent.tapIsEnabled(tap: tap) else { stop(); return false }
        active = true
        lastInput = ProcessInfo.processInfo.systemUptime
        let watchdog = DispatchSource.makeTimerSource(queue: .main)
        watchdog.schedule(deadline: .now() + 0.5, repeating: 0.5)
        watchdog.setEventHandler { [weak self] in
            guard let self = self, self.active, let tap = self.port else { return }
            if !CGEvent.tapIsEnabled(tap: tap) || ProcessInfo.processInfo.systemUptime - self.lastInput >= 60 {
                self.expire()
            }
        }
        timer = watchdog
        watchdog.resume()
        return true
    }

    func stop() {
        active = false
        timer?.cancel()
        timer = nil
        if let tap = port { CGEvent.tapEnable(tap: tap, enable: false) }
        if let s = source { CFRunLoopRemoveSource(CFRunLoopGetMain(), s, .commonModes) }
        if let tap = port { CFMachPortInvalidate(tap) }
        port = nil
        source = nil
        pending.removeAll()
        left = false; right = false; middle = false
    }

    deinit { stop() }

    private func expire() {
        guard active else { return }
        // Immediately pass input through. Never reactivate a disabled tap.
        active = false
        DispatchQueue.main.async { [weak self] in
            guard let self = self, self.port != nil, !self.active else { return }
            self.stop()
            self.expired?()
        }
    }

    private func route(_ type: CGEventType, _ event: CGEvent) -> Bool {
        guard active else { return false }
        if type == .tapDisabledByTimeout || type == .tapDisabledByUserInput {
            expire()
            return false
        }
        guard DualPointer.accepts(pid: event.getIntegerValueField(.eventSourceUnixProcessID),
                                  state: event.getIntegerValueField(.eventSourceStateID)) else { return false }
        let now = ProcessInfo.processInfo.systemUptime
        guard now - lastInput < 60, pending.count < 512 else { expire(); return false }
        let kind: Kind
        switch type {
        case .leftMouseDown: left = true; kind = .down
        case .leftMouseUp:
            guard left else { return false }
            left = false
            kind = .up
        case .rightMouseDown: right = true; lastInput = now; return true
        case .rightMouseUp:
            guard right else { return false }
            right = false
            kind = .right
        case .otherMouseDown:
            guard event.getIntegerValueField(.mouseEventButtonNumber) == 2 else { return false }
            middle = true
            lastInput = now
            return true
        case .otherMouseUp:
            guard middle, event.getIntegerValueField(.mouseEventButtonNumber) == 2 else { return false }
            middle = false
            kind = .middle
        case .mouseMoved: kind = left ? .drag : .motion
        case .leftMouseDragged:
            guard left else { return false }
            kind = .drag
        case .rightMouseDragged:
            guard right else { return false }
            kind = left ? .drag : .motion
        case .otherMouseDragged:
            guard middle, event.getIntegerValueField(.mouseEventButtonNumber) == 2 else { return false }
            kind = left ? .drag : .motion
        case .scrollWheel: lastInput = now; return true
        default: return false
        }
        lastInput = now
        let moving = kind == .motion || kind == .drag
        let sample = Sample(kind: kind, dx: moving ? event.getIntegerValueField(.mouseEventDeltaX) : 0,
                            dy: moving ? event.getIntegerValueField(.mouseEventDeltaY) : 0, time: now)
        pending.append(sample)
        if pending.count == 1 {
            DispatchQueue.main.async { [weak self] in
                guard let self = self, self.active else { return }
                let batch = self.pending
                self.pending.removeAll()
                self.consume?(batch)
            }
        }
        return true
    }
}

private final class InkTipView: NSView {
    override func draw(_ dirtyRect: NSRect) {
        let dot = NSBezierPath(ovalIn: bounds.insetBy(dx: 5, dy: 5))
        NSColor(calibratedRed: 0.94, green: 0.13, blue: 0.21, alpha: 1).setFill()
        dot.fill()
        NSColor.white.setStroke()
        dot.lineWidth = 2
        dot.stroke()
        NSColor.white.setFill()
        NSBezierPath(ovalIn: bounds.insetBy(dx: 9, dy: 9)).fill()
    }
}

@MainActor
final class DualPointer {
    private weak var canvas: InkCanvas?
    private let frame: NSRect
    private let onExit: () -> Void
    private var input: InkMouseTap?
    private var tip: NSPanel?
    private var point = CGPoint.zero

    init(canvas: InkCanvas, screen: NSScreen, onExit: @escaping () -> Void) {
        self.canvas = canvas
        self.frame = screen.frame
        self.onExit = onExit
    }

    // A conservative heuristic. A virtual HID driver may be indistinguishable
    // from hardware, so the host always provides an independent escape route.
    nonisolated static func accepts(pid: Int64, state: Int64) -> Bool {
        pid == 0 && state == Int64(CGEventSourceStateID.hidSystemState.rawValue)
    }

    nonisolated static func advance(_ point: CGPoint, dx: Int64, dy: Int64, within frame: CGRect) -> CGPoint {
        guard (-650...650).contains(dx), (-650...650).contains(dy), dx * dx + dy * dy <= 650 * 650 else {
            return point
        }
        return CGPoint(x: max(frame.minX, min(frame.maxX - 1, point.x + CGFloat(dx))),
                       y: max(frame.minY, min(frame.maxY - 1, point.y - CGFloat(dy))))
    }

    func start() -> Bool {
        guard input == nil, let window = canvas?.window, window.ignoresMouseEvents else { return false }
        let tap = InkMouseTap()
        tap.consume = { [weak self] batch in self?.deliver(batch) }
        tap.expired = { [weak self] in self?.finish() }
        guard tap.start() else { return false }
        input = tap
        point = CGPoint(x: frame.midX, y: frame.midY)
        let panel = NSPanel(contentRect: NSRect(x: 0, y: 0, width: 22, height: 22),
                            styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        panel.isReleasedWhenClosed = false
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = false
        panel.hidesOnDeactivate = false
        panel.ignoresMouseEvents = true
        panel.level = NSWindow.Level(rawValue: window.level.rawValue + 1)
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .ignoresCycle]
        panel.contentView = InkTipView(frame: NSRect(x: 0, y: 0, width: 22, height: 22))
        tip = panel
        moveTip()
        panel.orderFrontRegardless()
        return true
    }

    func stop() {
        input?.stop()
        input = nil
        tip?.orderOut(nil)
        tip = nil
    }

    private func finish() {
        guard input != nil else { return }
        stop()
        onExit()
    }

    private func moveTip() {
        tip?.setFrameOrigin(NSPoint(x: point.x - 11, y: point.y - 11))
    }

    private func deliver(_ batch: [InkMouseTap.Sample]) {
        for sample in batch {
            guard input != nil else { return }
            guard let canvas = canvas, let window = canvas.window, window.ignoresMouseEvents else {
                finish()
                return
            }
            point = Self.advance(point, dx: sample.dx, dy: sample.dy, within: frame)
            let type: NSEvent.EventType
            switch sample.kind {
            case .motion: type = .mouseMoved
            case .drag: type = .leftMouseDragged
            case .down: type = .leftMouseDown
            case .up: type = .leftMouseUp
            case .right: type = .rightMouseDown
            case .middle: canvas.handleMiddleDown(); continue
            }
            // Do not send these events through NSApp or the window server.
            // InkCanvas detects double taps from the local point and timestamp.
            guard let event = NSEvent.mouseEvent(with: type, location: window.convertPoint(fromScreen: point),
                modifierFlags: [], timestamp: sample.time, windowNumber: window.windowNumber,
                context: nil, eventNumber: 0, clickCount: 1, pressure: type == .leftMouseUp ? 0 : 1) else {
                finish()
                return
            }
            switch type {
            case .mouseMoved: canvas.mouseMoved(with: event)
            case .leftMouseDragged: canvas.mouseDragged(with: event)
            case .leftMouseDown: canvas.mouseDown(with: event)
            case .leftMouseUp: canvas.mouseUp(with: event)
            case .rightMouseDown: canvas.rightMouseDown(with: event)
            default: break
            }
        }
        moveTip()
    }
}
