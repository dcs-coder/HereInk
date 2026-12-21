import AppKit

// In-process only. Do not install taps, request permissions or change saved settings.
@MainActor
func runMacSelfTests() -> Int32 {
    var checks = 0
    func check(_ value: Bool, _ label: String) {
        if !value { fatalError("FAIL: " + label) }
        checks += 1
    }
    check(verifyMacHost(), "Control and default settings")
    check(MacUpdater.version("2.6.0")!.lexicographicallyPrecedes(MacUpdater.version("2.10.0")!), "numeric updates")
    check(MacUpdater.version("2.6.1-rc") == nil && MacUpdater.version("../") == nil, "only stable tags")
    check(SkydiveLink.matches(name: "Skydive", bundle: "", allowMain: false), "Skydive by name")
    check(!SkydiveLink.matches(name: "ChatGPT", bundle: "com.openai.chat", allowMain: false), "strict matching")
    check(SkydiveLink.matches(name: "ChatGPT", bundle: "com.openai.chat", allowMain: true), "explicit compatibility option")
    var gate = LinkGate(), starts = 0, stops = 0
    func tick(_ signal: Bool, _ busy: Bool = false) {
        gate.step(requested: signal, busy: busy, start: { starts += 1; return true }, stop: { stops += 1 })
    }
    tick(true, true); check(starts == 0, "never interrupt a gesture")
    tick(true); tick(true); check(starts == 1 && gate.automatic, "one activation")
    gate.manualExit(); tick(true); check(starts == 1, "respect manual exit")
    tick(false); tick(true); tick(false); check(starts == 2 && stops == 1, "automatic session release")
    let frame = CGRect(x: -500, y: 0, width: 500, height: 400)
    let p = CGPoint(x: -260, y: 200)
    check(DualPointer.accepts(pid: 0, state: 1), "hardware event")
    check(!DualPointer.accepts(pid: 334, state: 1) && !DualPointer.accepts(pid: 0, state: -1), "pass synthetic input through")
    check(DualPointer.advance(p, dx: 10, dy: 9, within: frame) == CGPoint(x: -250, y: 191), "independent cursor")
    check(DualPointer.advance(p, dx: 9999, dy: 1, within: frame) == p, "discard warp")

    let bounds = NSRect(x: 0, y: 0, width: 640, height: 480)
    let panel = NSPanel(contentRect: bounds, styleMask: .borderless, backing: .buffered, defer: false)
    let canvas = InkCanvas(frame: bounds)
    panel.contentView = canvas
    var exits = 0
    canvas.onExit = { [weak canvas] in exits += 1; canvas?.deactivate() }
    var now = ProcessInfo.processInfo.systemUptime
    func event(_ kind: NSEvent.EventType, _ x: CGFloat = 320, _ y: CGFloat = 220) -> NSEvent {
        now += 0.025
        return NSEvent.mouseEvent(with: kind, location: NSPoint(x: x, y: y), modifierFlags: [],
            timestamp: now, windowNumber: panel.windowNumber, context: nil, eventNumber: 1, clickCount: 1, pressure: 1)!
    }
    func click() {
        canvas.mouseDown(with: event(.leftMouseDown))
        canvas.mouseUp(with: event(.leftMouseUp))
    }
    func wait(_ seconds: TimeInterval) { RunLoop.current.run(until: Date().addingTimeInterval(seconds)) }
    click(); check(canvas.markCount == 1, "tap")
    click(); check(canvas.isEditingText && canvas.markCount == 0, "double click starts a draft")
    canvas.rightMouseDown(with: event(.rightMouseDown))
    check(!canvas.isEditingText && exits == 0, "draft cancel")
    canvas.mouseDown(with: event(.leftMouseDown))
    canvas.mouseDragged(with: event(.leftMouseDragged, 470, 220))
    wait(2.3)
    check(canvas.pinnedCount == 1, "held stroke turns persistent before release")
    canvas.mouseUp(with: event(.leftMouseUp, 470, 220))
    canvas.mouseDown(with: event(.leftMouseDown))
    wait(0.85)
    check(canvas.choosingShape, "radial menu")
    canvas.mouseDragged(with: event(.leftMouseDragged, 320, 310))
    canvas.mouseUp(with: event(.leftMouseUp, 320, 310))
    check(canvas.sizingShape, "sweep and release")
    canvas.mouseMoved(with: event(.mouseMoved, 410, 350))
    canvas.rightMouseDown(with: event(.rightMouseDown))
    check(!canvas.sizingShape && exits == 0 && canvas.pinnedCount == 1, "right cancels only preview")
    click()
    check(canvas.markCount == 2, "continue immediately")
    wait(3.4)
    check(canvas.markCount == 1 && canvas.pinnedCount == 1, "group expiry keeps fixed ink")
    canvas.handleMiddleDown()
    check(!canvas.hasInk && exits == 0, "clear and remain active")
    canvas.rightMouseDown(with: event(.rightMouseDown))
    check(exits == 1, "exit")
    print("PASS \(checks) macOS host, drawing, update and input checks")
    return 0
}
