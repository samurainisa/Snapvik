import AppKit

final class OverlayWindow: NSWindow {
    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { true }

    init(screen: NSScreen, canvas: Canvas) {
        super.init(contentRect: screen.frame, styleMask: .borderless, backing: .buffered, defer: false)
        title = "Snapvik · Разметка"
        isReleasedWhenClosed = false
        hasShadow = false
        backgroundColor = .black
        level = .init(rawValue: NSWindow.Level.statusBar.rawValue + 1)
        collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .ignoresCycle]
        acceptsMouseMovedEvents = true
        setFrame(screen.frame, display: false)
        contentView = canvas
        makeFirstResponder(canvas)
    }

    override func performKeyEquivalent(with event: NSEvent) -> Bool {
        if let canvas = contentView as? Canvas, canvas.handleCommand(event) { return true }
        return super.performKeyEquivalent(with: event)
    }
}

enum Output { case copy, pin, save }

/// The image always starts at local point (0,0). For smaller images the view's
/// bounds extend beyond it, leaving the palette room without scaling the export.
final class Canvas: NSView, NSTextFieldDelegate {
    private enum Drag {
        case create, move, resize(Int), draw
    }

    var onResult: ((Output, CGImage) -> Void)?
    var onCancel: (() -> Void)?
    var onError: ((Error) -> Void)?
    var pickWindow: ((CGPoint) -> Void)?
    var windowFrame: ((CGPoint) -> CGRect?)?
    private let image: CGImage
    private let extent: CGRect
    private let markup = Markup()
    private let palette: Palette
    private let bindings: Bindings
    private let quick: Bool
    private let mint = NSColor(srgbRed: 0.39, green: 0.95, blue: 0.80, alpha: 1)
    private var selected = CGRect.zero
    private var previous = CGRect.zero
    private var anchor = CGPoint.zero
    private var drag: Drag?
    private var tool = MarkTool.select
    private var preview: Mark?
    private var ink: NSColor = .systemRed
    private var thickness: CGFloat = 3
    private var input: NSTextField?
    private var textOrigin = CGPoint.zero
    private var showTools = true
    private var hasSelection: Bool { !selected.isEmpty && !selected.isNull }
    private var pixelScale: CGFloat { CGFloat(image.width) / extent.width }
    private var isPicking: Bool { pickWindow != nil }
    override var acceptsFirstResponder: Bool { true }
    override var isOpaque: Bool { true }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    init(image: CGImage, size: CGSize, imageSize: CGSize? = nil, full: Bool = false, quick: Bool = false,
         bindings: Bindings? = nil) {
        self.bindings = bindings ?? .shared
        palette = Palette(bindings: self.bindings)
        self.image = image
        self.quick = quick
        extent = CGRect(origin: .zero, size: imageSize ?? size)
        super.init(frame: CGRect(origin: .zero, size: size))
        setBoundsOrigin(CGPoint(x: round((extent.width - size.width) / 2),
                                y: round((extent.height - size.height) / 2)))
        if full { selected = extent }
        let defaults = UserDefaults.standard
        if let saved = defaults.data(forKey: "ink"),
           let value = try? NSKeyedUnarchiver.unarchivedObject(ofClass: NSColor.self, from: saved) {
            ink = value
        }
        let value = defaults.double(forKey: "width")
        if [2,3,5,8,12].contains(value) { thickness = CGFloat(value) }
        palette.onAction = { [weak self] action in self?.act(action) }
        addSubview(palette)
        palette.fit(maxWidth: size.width - 30)
        refresh()
        addTrackingArea(NSTrackingArea(rect: .zero, options: [.activeAlways, .inVisibleRect, .mouseMoved,
            .mouseEnteredAndExited, .cursorUpdate, .enabledDuringMouseDrag], owner: self, userInfo: nil))
    }

    required init?(coder: NSCoder) { fatalError("Programmatic view") }

    private func refresh() {
        palette.isHidden = !hasSelection || drag != nil || !showTools || isPicking || palette.isEmpty
        if !palette.isHidden {
            palette.update(tool: tool, color: ink, width: thickness, canUndo: markup.canUndo, canRedo: markup.canRedo)
            let x = min(bounds.maxX - palette.frame.width - 14, max(bounds.minX + 14, selected.midX - palette.frame.width / 2))
            let below = selected.minY - palette.frame.height - 14
            let above = selected.maxY + 14
            let y: CGFloat
            if below >= bounds.minY + 12 { y = below }
            else if above + palette.frame.height < bounds.maxY - 38 { y = above }
            else { y = bounds.minY + 18 }
            palette.setFrameOrigin(CGPoint(x: x.rounded(), y: y.rounded()))
        }
        needsDisplay = true
    }

    // Clockwise from bottom-left. Odd indices are edge handles.
    private func handles(_ r: CGRect) -> [CGPoint] {
        [CGPoint(x: r.minX, y: r.minY), CGPoint(x: r.minX, y: r.midY),
         CGPoint(x: r.minX, y: r.maxY), CGPoint(x: r.midX, y: r.maxY),
         CGPoint(x: r.maxX, y: r.maxY), CGPoint(x: r.maxX, y: r.midY),
         CGPoint(x: r.maxX, y: r.minY), CGPoint(x: r.midX, y: r.minY)]
    }

    private func handle(at point: CGPoint) -> Int? {
        guard hasSelection && tool == .select else { return nil }
        return handles(selected).firstIndex { abs($0.x - point.x) <= 7 && abs($0.y - point.y) <= 7 }
    }

    private func clamped(_ p: CGPoint, to r: CGRect) -> CGPoint {
        CGPoint(x: max(r.minX, min(r.maxX, p.x)), y: max(r.minY, min(r.maxY, p.y)))
    }

    private func location(_ event: NSEvent) -> CGPoint {
        let p = convert(event.locationInWindow, from: nil)
        return clamped(CGPoint(x: (p.x * pixelScale).rounded() / pixelScale,
                               y: (p.y * pixelScale).rounded() / pixelScale), to: extent)
    }

    private func updatePointer(_ event: NSEvent) {
        let p = location(event)
        if isPicking {
            selected = windowFrame?(p)?.intersection(extent) ?? .zero
            refresh()
            NSCursor.pointingHand.set()
        } else if !palette.isHidden && palette.frame.contains(convert(event.locationInWindow, from: nil)) {
            NSCursor.arrow.set()
        } else if let handle = handle(at: p) {
            if handle == 1 || handle == 5 { NSCursor.resizeLeftRight.set() }
            else if handle == 3 || handle == 7 { NSCursor.resizeUpDown.set() }
            else { NSCursor.crosshair.set() }
        } else if hasSelection && selected.contains(p) && tool == .select {
            NSCursor.openHand.set()
        } else if tool == .text {
            NSCursor.iBeam.set()
        } else { NSCursor.crosshair.set() }
    }

    override func mouseMoved(with event: NSEvent) { updatePointer(event) }
    override func mouseEntered(with event: NSEvent) { updatePointer(event) }
    override func cursorUpdate(with event: NSEvent) { updatePointer(event) }
    override func mouseExited(with event: NSEvent) {
        if isPicking { selected = .zero; refresh() }
    }

    override func mouseDown(with event: NSEvent) {
        if input != nil { finishText(); return }
        window?.makeKey()
        window?.makeFirstResponder(self)
        let p = location(event)
        if let pickWindow { pickWindow(p); return }
        anchor = p
        previous = selected
        if let index = handle(at: p) {
            drag = .resize(index)
        } else if hasSelection && selected.contains(p) {
            switch tool {
            case .select:
                if event.clickCount == 2 {
                    palette.trigger(bindings.doubleClick, anchor: p, in: self)
                    return
                }
                drag = .move
                NSCursor.closedHand.set()
            case .text: startText(at: p)
            case .number:
                markup.append(Mark(tool: .number, points: [p], color: ink, width: thickness, number: markup.nextNumber))
            default:
                drag = .draw
                preview = Mark(tool: tool, points: [p], color: ink, width: thickness)
            }
        } else {
            guard extent.contains(convert(event.locationInWindow, from: nil)) || !hasSelection else { return }
            drag = .create
            selected = .zero
            tool = .select
        }
        refresh()
    }

    override func mouseDragged(with event: NSEvent) {
        guard let drag else { return }
        var p = location(event)
        switch drag {
        case .create:
            if event.modifierFlags.contains(.shift) {
                let d = min(abs(p.x - anchor.x), abs(p.y - anchor.y))
                p = CGPoint(x: anchor.x + (p.x >= anchor.x ? d : -d), y: anchor.y + (p.y >= anchor.y ? d : -d))
            }
            selected = CGRect(x: anchor.x, y: anchor.y, width: p.x - anchor.x, height: p.y - anchor.y).standardized
        case .move:
            let corner = CGPoint(x: previous.minX + p.x - anchor.x, y: previous.minY + p.y - anchor.y)
            selected.origin = clamped(corner, to: CGRect(x: 0, y: 0, width: extent.width - previous.width,
                                                        height: extent.height - previous.height))
        case .resize(let i):
            var x0 = previous.minX, x1 = previous.maxX, y0 = previous.minY, y1 = previous.maxY
            if [0,1,2].contains(i) { x0 = p.x }
            if [4,5,6].contains(i) { x1 = p.x }
            if [2,3,4].contains(i) { y1 = p.y }
            if [0,6,7].contains(i) { y0 = p.y }
            selected = CGRect(x: x0, y: y0, width: x1-x0, height: y1-y0).standardized
        case .draw:
            p = clamped(p, to: selected)
            if tool == .pen { preview?.points.append(p) }
            else {
                if event.modifierFlags.contains(.shift) && (tool == .line || tool == .arrow) {
                    let dx = p.x - anchor.x, dy = p.y - anchor.y
                    let step = CGFloat.pi / 4
                    let angle = (atan2(dy, dx) / step).rounded() * step
                    let length = hypot(dx, dy)
                    p = clamped(CGPoint(x: anchor.x + cos(angle) * length, y: anchor.y + sin(angle) * length), to: selected)
                }
                preview?.points = [anchor, p]
            }
        }
        needsDisplay = true
    }

    override func mouseUp(with event: NSEvent) {
        guard let drag else { return }
        self.drag = nil
        if let mark = preview, mark.tool == .pen || mark.points.count > 1 { markup.append(mark) }
        preview = nil
        if selected.width < 1 || selected.height < 1 || selected.isNull { selected = previous }
        else if case .create = drag {
            showTools = true
            if quick && previous.isEmpty { output(.copy); return }
        }
        updatePointer(event)
        refresh()
    }

    private func startText(at point: CGPoint) {
        let size = max(16, 13 + thickness * 2)
        let field = NSTextField()
        field.font = NSFont.systemFont(ofSize: size, weight: .semibold)
        field.appearance = NSAppearance(named: .darkAqua)
        field.placeholderString = "Текст"
        field.isBezeled = true
        field.bezelStyle = .roundedBezel
        field.usesSingleLineMode = true
        field.lineBreakMode = .byClipping
        let height = size + 14
        let width = min(max(150, selected.maxX - point.x + 14), bounds.width - 16)
        textOrigin = CGPoint(x: point.x, y: max(selected.minY, min(point.y - size / 2, selected.maxY - size - 5)))
        field.frame = CGRect(x: max(bounds.minX + 8, min(point.x - 6, bounds.maxX - width - 8)),
                             y: max(bounds.minY + 4, min(textOrigin.y - 5, bounds.maxY - height - 4)),
                             width: width, height: height)
        field.delegate = self
        input = field
        addSubview(field)
        window?.makeFirstResponder(field)
    }

    private func finishText(cancel: Bool = false) {
        guard let field = input else { return }
        input = nil
        let value = field.stringValue
        field.delegate = nil
        field.removeFromSuperview()
        window?.makeFirstResponder(self)
        if !cancel && !value.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            let font = field.font ?? .systemFont(ofSize: 16)
            let length = (value as NSString).size(withAttributes: [.font: font]).width
            textOrigin.x = max(selected.minX, min(textOrigin.x, selected.maxX - length - 2))
            markup.append(Mark(tool: .text, points: [textOrigin], color: ink, width: thickness, text: value))
        }
        refresh()
    }

    func control(_ control: NSControl, textView: NSTextView, doCommandBy command: Selector) -> Bool {
        if command == #selector(NSResponder.cancelOperation(_:)) { finishText(cancel: true); return true }
        if command == #selector(NSResponder.insertNewline(_:)) { finishText(); return true }
        return false
    }

    func controlTextDidEndEditing(_ obj: Notification) { finishText() }

    private func output(_ operation: Output) {
        guard hasSelection, !isPicking, drag == nil else { return }
        finishText()
        guard let rendered = markup.export(image: image, canvas: extent.size, selection: selected) else {
            onError?(ShotError.export)
            return
        }
        onResult?(operation, rendered)
    }

    private func act(_ action: PaletteAction) {
        finishText()
        switch action {
        case .tool(let value): tool = value
        case .color(let value):
            ink = value
            UserDefaults.standard.set(try? NSKeyedArchiver.archivedData(withRootObject: value, requiringSecureCoding: true),
                                      forKey: "ink")
        case .width(let value):
            thickness = value
            UserDefaults.standard.set(Double(value), forKey: "width")
        case .undo: markup.undo()
        case .redo: markup.redo()
        case .copy: output(.copy); return
        case .save: output(.save); return
        case .pin: output(.pin); return
        case .cancel: onCancel?(); return
        }
        refresh()
    }

    override func menu(for event: NSEvent) -> NSMenu? {
        guard drag == nil else { return nil }
        return palette.contextMenu(hasSelection: hasSelection && !isPicking)
    }

    @discardableResult
    func handleCommand(_ event: NSEvent) -> Bool {
        guard input == nil, let id = bindings.action(event, in: .editor) else { return false }
        if id == "cancel" || id == "close" { onCancel?(); return true }
        guard !isPicking, drag == nil else { return false }
        if id == "all" || (id == "full" && !hasSelection) {
            selected = extent
            refresh()
            return true
        }
        guard hasSelection else { return true }
        switch id {
        case "toolbar": showTools.toggle()
        case "clear", "clearForward": markup.clear()
        case "left", "right", "up", "down", "left10", "right10", "up10", "down10":
            let step = (id.hasSuffix("10") ? 10 : 1) / pixelScale
            let dx: CGFloat = id.hasPrefix("left") ? -step : (id.hasPrefix("right") ? step : 0)
            let dy: CGFloat = id.hasPrefix("down") ? -step : (id.hasPrefix("up") ? step : 0)
            selected.origin = clamped(CGPoint(x: selected.minX + dx, y: selected.minY + dy),
                                      to: CGRect(x: 0, y: 0, width: extent.width - selected.width,
                                                 height: extent.height - selected.height))
        default:
            let origin = CGPoint(x: selected.midX, y: selected.midY)
            palette.trigger(id, anchor: origin, in: self)
            return true
        }
        refresh()
        return true
    }

    override func keyDown(with event: NSEvent) { handleCommand(event) }

    override func cancelOperation(_ sender: Any?) { onCancel?() }

    override func draw(_ dirtyRect: NSRect) {
        guard let context = NSGraphicsContext.current?.cgContext else { return }
        context.setFillColor(NSColor(white: 0.085, alpha: 1).cgColor)
        context.fill(bounds)
        context.draw(image, in: extent)
        let dim = NSBezierPath(rect: extent)
        dim.windingRule = .evenOdd
        if hasSelection { dim.appendRect(selected) }
        NSColor.black.withAlphaComponent(hasSelection ? 0.51 : 0.30).setFill()
        dim.fill()

        if isPicking || !hasSelection {
            var hints = [isPicking ? "Выберите окно" : (quick ? "Выделите область для копирования" : "Выделите область")]
            let full = bindings.label("full")
            if !isPicking && !full.isEmpty { hints.append("\(full)  Весь экран") }
            let close = ["cancel", "close"].map { bindings.label($0) }.first { !$0.isEmpty }
            hints.append(close.map { "\($0)  Отмена" } ?? "Правый щелчок  Меню")
            let hint = hints.joined(separator: "    ·    ")
            label(hint, center: CGPoint(x: bounds.midX, y: bounds.maxY - 72))
        }
        guard hasSelection else { return }
        if isPicking {
            context.setFillColor(mint.withAlphaComponent(0.13).cgColor)
            context.fill(selected)
        } else {
            markup.draw(in: selected)
            context.saveGState()
            context.clip(to: selected)
            preview?.draw()
            context.restoreGState()
        }
        if !showTools && drag == nil { return }
        context.setStrokeColor(NSColor.black.withAlphaComponent(0.46).cgColor)
        context.stroke(selected, width: 3)
        context.setStrokeColor(mint.cgColor)
        context.stroke(selected, width: 1.5)
        guard !isPicking else { return }
        if tool == .select && drag == nil {
            for p in handles(selected) {
                let rect = CGRect(x: p.x - 3.5, y: p.y - 3.5, width: 7, height: 7)
                context.setFillColor(NSColor.white.cgColor)
                context.fillEllipse(in: rect)
                context.setStrokeColor(NSColor.black.withAlphaComponent(0.45).cgColor)
                context.setLineWidth(1)
                context.strokeEllipse(in: rect)
            }
        }
        if selected != extent || drag != nil {
            let pixels = selected.applying(CGAffineTransform(scaleX: pixelScale, y: CGFloat(image.height) / extent.height)).integral
            let size = "\(Int(pixels.width)) × \(Int(pixels.height))"
            let x = min(bounds.maxX - 70, max(bounds.minX + 70, selected.minX + 53))
            var y = selected.maxY + 32 > bounds.maxY ? selected.maxY - 21 : selected.maxY + 21
            if !palette.isHidden && palette.frame.insetBy(dx: -50, dy: -14).contains(CGPoint(x: x, y: y)) {
                y = selected.maxY - 21
            }
            label(size, center: CGPoint(x: x, y: y), small: true)
        }
    }

    private func label(_ value: String, center: CGPoint, small: Bool = false) {
        let font = NSFont.monospacedDigitSystemFont(ofSize: small ? 12 : 13, weight: .medium)
        let text = NSAttributedString(string: value, attributes: [.font: font, .foregroundColor: NSColor.white])
        let size = text.size()
        let box = CGRect(x: round(center.x - size.width / 2), y: round(center.y - size.height / 2),
                         width: ceil(size.width), height: ceil(size.height))
        let pill = NSBezierPath(roundedRect: box.insetBy(dx: small ? -10 : -16, dy: small ? -5 : -9),
                                xRadius: small ? 9 : 16, yRadius: small ? 9 : 16)
        NSColor(white: 0.08, alpha: 0.91).setFill()
        pill.fill()
        NSColor(white: 1, alpha: 0.17).setStroke()
        pill.stroke()
        text.draw(at: box.origin)
    }
}
