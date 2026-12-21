import AppKit

// Keyboard/IME focus belongs to the native text view. The canvas still owns
// mouse clicks, even if the pointer happens to be directly over the draft.
private final class InkEditor: NSTextView {
    var finish: ((Bool) -> Void)?
    override func hitTest(_ point: NSPoint) -> NSView? { nil }

    override func keyDown(with event: NSEvent) {
        if !hasMarkedText() {
            if event.keyCode == 53 { finish?(false); return }
            if event.keyCode == 36 || event.keyCode == 76 {
                if event.modifierFlags.contains(.shift) { insertNewline(nil) }
                else { finish?(true) }
                return
            }
        }
        super.keyDown(with: event)
    }

    override func performKeyEquivalent(with event: NSEvent) -> Bool {
        guard event.modifierFlags.intersection([.command, .option, .control]) == .command
            else { return super.performKeyEquivalent(with: event) }
        switch event.charactersIgnoringModifiers?.lowercased() {
        case "a": selectAll(nil)
        case "x": cut(nil)
        case "c": copy(nil)
        case "v": paste(nil)
        case "z":
            if event.modifierFlags.contains(.shift) { undoManager?.redo() }
            else { undoManager?.undo() }
        default: return super.performKeyEquivalent(with: event)
        }
        return true
    }
}

final class InkCanvas: NSView {
    var onExit: (() -> Void)?
    var hasInk: Bool { !marks.isEmpty }
    var isEditingText: Bool { editor != nil }
    var hasPendingGesture: Bool { state != .idle }
    var markCount: Int { marks.count }
    var pinnedCount: Int { marks.filter { $0.pinned }.count }
    var choosingShape: Bool { state == .wheel }
    var sizingShape: Bool { state == .sizing }
    override var isFlipped: Bool { true }
    override var acceptsFirstResponder: Bool { true }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    private enum State { case idle, tap, stroke, wheel, sizing, placing, writing, pressingText, fixed }
    private enum Figure: String, CaseIterable {
        case box = "矩形", circle = "圆形", triangle = "三角形", oval = "椭圆"
        case square = "正方形", diamond = "菱形", line = "直线", arrow = "箭头"
    }
    private enum Mark {
        case shape(NSBezierPath)
        case label(String, NSPoint)
    }
    private struct Entry {
        let mark: Mark
        let pinned: Bool
    }

    private var state: State = .idle
    private var marks: [Entry] = []
    private var anchor = NSPoint.zero
    private var pointer = NSPoint.zero
    private var path: NSBezierPath?
    private var lastTap: TimeInterval?
    private var lastTapPoint = NSPoint.zero
    private var holdTimer: Timer?
    private var clearTimer: Timer?
    private var stillAt = NSPoint.zero
    private var hub = NSPoint.zero
    private var sweeping = false
    private var choice: Figure?
    private var editor: InkEditor?
    private var swap: Bool { UserDefaults.standard.bool(forKey: "swap") }
    private let scarlet = NSColor(srgbRed: 0.99, green: 0.15, blue: 0.23, alpha: 1)
    private let gold = NSColor(srgbRed: 1, green: 0.86, blue: 0, alpha: 1)
    private let night = NSColor(srgbRed: 0.067, green: 0.11, blue: 0.18, alpha: 0.96)
    private let mint = NSColor(srgbRed: 0.52, green: 0.93, blue: 0.82, alpha: 1)

    private func distance(_ a: NSPoint, _ b: NSPoint) -> CGFloat {
        hypot(a.x - b.x, a.y - b.y)
    }

    private func local(_ event: NSEvent) -> NSPoint {
        convert(event.locationInWindow, from: nil)
    }

    private func fit(_ p: NSPoint, _ size: NSSize) -> NSRect {
        let x = min(max(6, p.x), bounds.width - size.width - 6)
        let y = min(max(6, p.y), bounds.height - size.height - 6)
        return NSRect(origin: NSPoint(x: x, y: y), size: size)
    }

    private func pauseTimers() {
        holdTimer?.invalidate()
        clearTimer?.invalidate()
        holdTimer = nil
        clearTimer = nil
    }

    private func resetGesture() {
        pauseTimers()
        lastTap = nil
        choice = nil
        path = nil
        sweeping = false
        state = .idle
        if let input = editor {
            editor = nil
            input.finish = nil
            window?.makeFirstResponder(self)
            input.removeFromSuperview()
        }
        needsDisplay = true
    }

    func clearAll() {
        resetGesture()
        marks.removeAll()
    }

    func deactivate() {
        resetGesture()
        marks.removeAll { !$0.pinned }
    }

    func undoLast() {
        if let input = editor { input.undoManager?.undo(); return }
        if state != .idle { resetGesture() }
        else if !marks.isEmpty {
            lastTap = nil
            marks.removeLast()
            needsDisplay = true
        }
        scheduleClear()
    }

    func cancelOrExit() {
        switch state {
        case .wheel, .sizing, .placing, .writing, .pressingText:
            resetGesture()
            scheduleClear()
        default: onExit?()
        }
    }

    override func keyDown(with event: NSEvent) {
        if event.keyCode == 53 { cancelOrExit(); return }
        if event.modifierFlags.contains(.command), event.charactersIgnoringModifiers == "z" {
            undoLast()
            return
        }
        super.keyDown(with: event)
    }

    // NSRunLoopCommonModes covers both pointer tracking and normal dispatch.
    private func armHold(_ key: String, at p: NSPoint) {
        holdTimer?.invalidate()
        holdTimer = nil
        stillAt = p
        let seconds = UserDefaults.standard.double(forKey: key)
        guard seconds.isFinite, seconds > 0 else { return }
        let t = Timer(timeInterval: seconds, target: self, selector: #selector(held(_:)), userInfo: nil, repeats: false)
        holdTimer = t
        RunLoop.main.add(t, forMode: .common)
    }

    @objc private func held(_ timer: Timer) {
        guard timer === holdTimer else { return }
        holdTimer = nil
        switch state {
        case .tap:
            lastTap = nil
            state = .wheel
            sweeping = true
            let frame = fit(NSPoint(x: anchor.x - 135, y: anchor.y - 135), NSSize(width: 270, height: 270))
            hub = NSPoint(x: frame.midX, y: frame.midY)
            needsDisplay = true
        case .stroke, .placing:
            if let active = path { finish(.shape(active), pinned: true) }
        case .pressingText: commitText(pinned: true)
        default: break
        }
    }

    private func scheduleClear() {
        clearTimer?.invalidate()
        clearTimer = nil
        let delay = UserDefaults.standard.double(forKey: "clearSeconds")
        guard delay.isFinite, delay > 0, state == .idle, marks.contains(where: { !$0.pinned }) else { return }
        let t = Timer(timeInterval: delay, target: self, selector: #selector(expire(_:)), userInfo: nil, repeats: false)
        clearTimer = t
        RunLoop.main.add(t, forMode: .common)
    }

    @objc private func expire(_ timer: Timer) {
        guard timer === clearTimer, state == .idle else { return }
        clearTimer = nil
        lastTap = nil
        marks.removeAll { !$0.pinned }
        needsDisplay = true
    }

    private func finish(_ mark: Mark, pinned: Bool = false) {
        resetGesture()
        marks.append(Entry(mark: mark, pinned: pinned))
        // A pinned mark is already final. Ignore any further drag packets until
        // release, and do not start expiring the rest of the group prematurely.
        if pinned { state = .fixed }
        else { scheduleClear() }
    }

    private func startText() {
        resetGesture()
        state = .writing
        let size = NSSize(width: min(344, bounds.width - 16), height: 88)
        let rect = fit(NSPoint(x: anchor.x + 12, y: anchor.y + 12), size)
        let input = InkEditor(frame: rect)
        input.isRichText = false
        input.importsGraphics = false
        input.allowsUndo = true
        input.isHorizontallyResizable = false
        input.isVerticallyResizable = false
        input.textContainer?.widthTracksTextView = true
        input.font = .systemFont(ofSize: 19, weight: .medium)
        input.textColor = .white
        input.insertionPointColor = mint
        input.backgroundColor = night
        input.drawsBackground = true
        input.textContainerInset = NSSize(width: 8, height: 9)
        input.wantsLayer = true
        input.layer?.cornerRadius = 10
        input.layer?.masksToBounds = true
        input.layer?.borderWidth = 2
        input.layer?.borderColor = mint.cgColor
        input.finish = { [weak self] place in
            guard let self = self else { return }
            if place { self.commitText(pinned: false) } else { self.cancelOrExit() }
        }
        addSubview(input)
        editor = input
        focus(input)
    }

    private func focus(_ input: InkEditor) {
        guard window?.isVisible == true else { return }
        NSApp.activate(ignoringOtherApps: true)
        window?.makeKey()
        window?.makeFirstResponder(input)
    }

    private func commitText(pinned: Bool) {
        guard let input = editor else { return }
        let text = input.string.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty && !input.hasMarkedText() else {
            state = .writing
            focus(input)
            return
        }
        finish(.label(text, anchor), pinned: pinned)
    }

    override func mouseDown(with event: NSEvent) {
        let p = local(event)
        pauseTimers()
        pointer = p
        if let input = editor {
            if !input.hasMarkedText() && !input.string.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                state = .pressingText
                armHold("fixSeconds", at: p)
            } else { focus(input) }
            return
        }
        window?.makeFirstResponder(self)
        switch state {
        case .wheel:
            sweeping = false
            choice = hit(p)
        case .sizing:
            guard let figure = choice else { return }
            path = geometry(figure, from: anchor, to: p)
            state = .placing
            armHold("fixSeconds", at: p)
        default:
            anchor = p
            state = .tap
            path = nil
            armHold("holdSeconds", at: p)
        }
        needsDisplay = true
    }

    private func drag(_ p: NSPoint) {
        if state == .tap && distance(anchor, p) > 4 {
            state = .stroke
            lastTap = nil
            path = NSBezierPath()
            path?.move(to: anchor)
            armHold("fixSeconds", at: p)
        }
        if state == .stroke {
            if distance(pointer, p) > 0.25 {
                path?.line(to: p)
                let dirty = NSRect(x: min(pointer.x, p.x), y: min(pointer.y, p.y),
                                   width: abs(pointer.x-p.x), height: abs(pointer.y-p.y))
                setNeedsDisplay(dirty.insetBy(dx: -8, dy: -8))
            }
        } else if state == .wheel {
            choice = hit(p)
            needsDisplay = true
        }
        if (state == .stroke || state == .placing || state == .pressingText) && distance(stillAt, p) > 4 {
            armHold("fixSeconds", at: p)
        }
        pointer = p
    }

    override func mouseDragged(with event: NSEvent) { drag(local(event)) }

    override func mouseMoved(with event: NSEvent) {
        pointer = local(event)
        if state == .wheel { choice = hit(pointer); needsDisplay = true }
        if state == .sizing, let figure = choice {
            path = geometry(figure, from: anchor, to: pointer)
            needsDisplay = true
        }
    }

    override func mouseUp(with event: NSEvent) {
        let p = local(event)
        drag(p)
        holdTimer?.invalidate()
        holdTimer = nil
        switch state {
        case .tap:
            if let first = lastTap, event.timestamp - first <= NSEvent.doubleClickInterval,
               distance(lastTapPoint, anchor) < 6, !marks.isEmpty {
                marks.removeLast()
                anchor = lastTapPoint
                startText()
            } else {
                let ring = NSRect(x: anchor.x-16, y: anchor.y-16, width: 32, height: 32)
                finish(.shape(NSBezierPath(ovalIn: ring)))
                lastTap = event.timestamp
                lastTapPoint = anchor
            }
        case .stroke, .placing:
            if let active = path { finish(.shape(active)) }
        case .fixed:
            state = .idle
            scheduleClear()
        case .pressingText: commitText(pinned: false)
        case .wheel:
            sweeping = false
            if let figure = choice {
                state = .sizing
                path = geometry(figure, from: anchor, to: p)
            }
            needsDisplay = true
        default: break
        }
    }

    override func rightMouseDown(with event: NSEvent) {
        if editor != nil || state == .wheel || state == .sizing || state == .placing {
            cancelOrExit()
        } else if swap { clearAll() }
        else { onExit?() }
    }

    override func otherMouseDown(with event: NSEvent) {
        if event.buttonNumber == 2 { handleMiddleDown() }
    }

    func handleMiddleDown() {
        if swap && editor == nil { onExit?() }
        else { clearAll() }
    }

    private func geometry(_ figure: Figure, from a: NSPoint, to b: NSPoint, icon: Bool = false) -> NSBezierPath {
        let line = NSBezierPath()
        let r = icon ? CGFloat(1) : CGFloat(8)
        let dx = b.x - a.x, dy = b.y - a.y
        var x = max(r, abs(dx)), y = max(r, abs(dy))
        if figure == .circle { x = max(r, hypot(dx, dy)); y = x }
        if figure == .square { x = max(x, y); y = x }
        let box = NSRect(x: a.x-x, y: a.y-y, width: 2*x, height: 2*y)
        switch figure {
        case .box, .square: return NSBezierPath(rect: box)
        case .oval, .circle: return NSBezierPath(ovalIn: box)
        case .triangle, .diamond:
            line.move(to: NSPoint(x: a.x, y: box.minY))
            if figure == .triangle {
                line.line(to: NSPoint(x: box.maxX, y: box.maxY))
                line.line(to: NSPoint(x: box.minX, y: box.maxY))
            } else {
                line.line(to: NSPoint(x: box.maxX, y: a.y))
                line.line(to: NSPoint(x: a.x, y: box.maxY))
                line.line(to: NSPoint(x: box.minX, y: a.y))
            }
            line.close()
        case .line, .arrow:
            line.move(to: a)
            line.line(to: b)
            if figure == .arrow {
                let angle = atan2(dy, dx)
                let length = min(icon ? 9 : 20, hypot(dx, dy) * 0.48)
                for theta in [angle - 0.54, angle + 0.54] {
                    line.move(to: b)
                    line.line(to: NSPoint(x: b.x-length*cos(theta), y: b.y-length*sin(theta)))
                }
            }
        }
        return line
    }

    private func centerText(_ text: String, _ p: NSPoint, size: CGFloat, color: NSColor) {
        let attrs: [NSAttributedString.Key: Any] = [
            .font: NSFont.systemFont(ofSize: size, weight: .medium), .foregroundColor: color
        ]
        let dims = (text as NSString).size(withAttributes: attrs)
        (text as NSString).draw(at: NSPoint(x: p.x-dims.width/2, y: p.y-dims.height/2), withAttributes: attrs)
    }

    private func badge(_ text: String, near p: NSPoint, width: CGFloat) {
        let rect = fit(p, NSSize(width: width, height: 29))
        night.setFill()
        NSBezierPath(roundedRect: rect, xRadius: 9, yRadius: 9).fill()
        centerText(text, NSPoint(x: rect.midX, y: rect.midY), size: 12, color: .white)
    }

    private func hit(_ p: NSPoint) -> Figure? {
        if sweeping && distance(p, anchor) < 10 { return nil }
        let r = distance(p, hub)
        guard r > 51 && r < (sweeping ? 170 : 132) else { return nil }
        let angle = atan2(p.x - hub.x, hub.y - p.y)
        let index = Int((angle / (.pi/4)).rounded())
        return Figure.allCases[(index+8)%8]
    }

    private func wheel() {
        night.setFill()
        NSBezierPath(ovalIn: NSRect(x: hub.x-135, y: hub.y-135, width: 270, height: 270)).fill()
        for (index, figure) in Figure.allCases.enumerated() {
            let angle = CGFloat(index)*45 - 90
            let theta = angle * .pi / 180
            let hot = figure == choice
            let tile = NSBezierPath()
            tile.appendArc(withCenter: hub, radius: 131, startAngle: angle-21.8, endAngle: angle+21.8, clockwise: false)
            tile.appendArc(withCenter: hub, radius: 52, startAngle: angle+21, endAngle: angle-21, clockwise: true)
            tile.close()
            (hot ? mint : NSColor(srgbRed: 0.15, green: 0.21, blue: 0.3, alpha: 1)).setFill()
            tile.fill()
            let x = hub.x+91*cos(theta), y = hub.y+91*sin(theta)
            let tint: NSColor = hot ? night : .white
            let symbol: NSBezierPath
            switch figure {
            case .arrow, .line:
                symbol = geometry(figure, from: NSPoint(x: x-11, y: y-3), to: NSPoint(x: x+11, y: y-17), icon: true)
            default:
                let equal = figure == .circle || figure == .square
                symbol = geometry(figure, from: NSPoint(x: x, y: y-10),
                                  to: NSPoint(x: x+(equal ? 9 : 12), y: y-(figure == .circle ? 10 : 2)), icon: true)
            }
            tint.setStroke()
            symbol.lineJoinStyle = .round
            symbol.lineCapStyle = .round
            symbol.lineWidth = 2
            symbol.stroke()
            centerText(figure.rawValue, NSPoint(x: x, y: y+13), size: 12, color: tint)
        }
        let prompt = sweeping ? (choice == nil ? "滑向图形" : "松开选择") : "点击选择"
        centerText(prompt, NSPoint(x: hub.x, y: hub.y-10), size: 14, color: mint)
        centerText("右键取消", NSPoint(x: hub.x, y: hub.y+12), size: 12, color: .white)
    }

    private func paint(_ line: NSBezierPath, color: NSColor) {
        line.lineJoinStyle = .round
        line.lineCapStyle = .round
        NSColor.black.withAlphaComponent(0.28).setStroke()
        line.lineWidth = 7
        line.stroke()
        NSColor.white.withAlphaComponent(0.92).setStroke()
        line.lineWidth = 5.5
        line.stroke()
        color.setStroke()
        line.lineWidth = 3.5
        line.stroke()
    }

    private func drawLabel(_ text: String, at p: NSPoint, pinned: Bool) {
        let tint = pinned ? gold : scarlet
        let attrs: [NSAttributedString.Key: Any] = [
            .font: NSFont.systemFont(ofSize: 19, weight: .medium),
            .foregroundColor: pinned ? gold : NSColor.white
        ]
        let limit = NSSize(width: min(420, bounds.width-44), height: bounds.height-40)
        let options: NSString.DrawingOptions = [.usesLineFragmentOrigin, .usesFontLeading, .truncatesLastVisibleLine]
        let dims = (text as NSString).boundingRect(with: limit, options: options, attributes: attrs)
        let size = NSSize(width: min(limit.width, ceil(dims.width))+26, height: min(limit.height, ceil(dims.height))+18)
        let x = p.x+size.width+19 > bounds.maxX ? p.x-size.width-12 : p.x+12
        let rect = fit(NSPoint(x: x, y: p.y+12), size)
        let line = NSBezierPath()
        line.move(to: p)
        line.line(to: NSPoint(x: rect.midX, y: rect.midY))
        line.lineWidth = 3
        tint.setStroke()
        line.stroke()
        tint.setFill()
        NSBezierPath(ovalIn: NSRect(x: p.x-4, y: p.y-4, width: 8, height: 8)).fill()
        let box = NSBezierPath(roundedRect: rect, xRadius: 10, yRadius: 10)
        night.setFill()
        box.fill()
        box.lineWidth = 2.5
        box.stroke()
        (text as NSString).draw(with: rect.insetBy(dx: 12, dy: 8), options: options, attributes: attrs)
    }

    override func draw(_ dirtyRect: NSRect) {
        // A nearly transparent backing keeps the active canvas hit-testable.
        // The host switches the entire panel to click-through when inactive.
        (window?.ignoresMouseEvents == false ? NSColor.black.withAlphaComponent(0.005) : NSColor.clear).setFill()
        dirtyRect.fill(using: .copy)
        for entry in marks {
            switch entry.mark {
            case .shape(let line):
                if line.bounds.insetBy(dx: -6, dy: -6).intersects(dirtyRect) {
                    paint(line, color: entry.pinned ? gold : scarlet)
                }
            case .label(let text, let p): drawLabel(text, at: p, pinned: entry.pinned)
            }
        }
        if let active = path { paint(active, color: scarlet) }
        if state == .wheel { wheel() }
        if state == .sizing {
            badge("移动调整大小  ·  左键放置  ·  右键取消",
                  near: NSPoint(x: pointer.x+14, y: pointer.y+19), width: 236)
        }
        if let input = editor {
            let y = input.frame.minY > 40 ? input.frame.minY-35 : input.frame.maxY+6
            let help = UserDefaults.standard.double(forKey: "fixSeconds") > 0
                ? "左键放置  ·  按住固定  ·  右键取消  ·  ⇧↩ 换行" : "左键放置  ·  右键取消  ·  ⇧↩ 换行"
            badge(help,
                  near: NSPoint(x: input.frame.minX, y: y), width: 285)
        }
    }
}
