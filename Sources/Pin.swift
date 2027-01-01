import AppKit

@MainActor
final class Pins {
    private var panels: [ObjectIdentifier: PinPanel] = [:]
    var count: Int { panels.count }
    var onChange: ((Int) -> Void)?
    var onSave: ((CGImage) -> Void)?
    var onCopy: ((CGImage) -> Void)?

    init() {}

    func show(_ image: CGImage, scale: CGFloat, on screen: NSScreen) {
        let panel = PinPanel(image: image, scale: scale, screen: screen, offset: count % 7)
        panel.owner = self
        panels[ObjectIdentifier(panel)] = panel
        panel.orderFrontRegardless()
        onChange?(count)
    }

    func closeAll() {
        for panel in Array(panels.values) { panel.close() }
    }

    fileprivate func remove(_ panel: PinPanel) {
        panels.removeValue(forKey: ObjectIdentifier(panel))
        onChange?(count)
    }
}

private final class PinPanel: NSPanel, NSWindowDelegate {
    weak var owner: Pins?
    let snapshot: CGImage
    private let natural: CGSize
    private var zoom: CGFloat = 1

    init(image: CGImage, scale: CGFloat, screen: NSScreen, offset: Int) {
        snapshot = image
        let ratio = scale > 0 && scale.isFinite ? scale : 1
        natural = CGSize(width: CGFloat(image.width) / ratio, height: CGFloat(image.height) / ratio)
        super.init(contentRect: .zero, styleMask: [.borderless, .nonactivatingPanel],
                   backing: .buffered, defer: false)
        delegate = self
        isReleasedWhenClosed = false
        isOpaque = false
        backgroundColor = .clear
        hasShadow = true
        level = .floating
        isFloatingPanel = true
        hidesOnDeactivate = false
        collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .ignoresCycle]
        title = "Закреплённый снимок"
        contentView = PinView(frame: .zero)

        let area = screen.visibleFrame.insetBy(dx: 18, dy: 18)
        let cascade = CGFloat(offset) * 24
        let size = fittedSize(1, area: area, fraction: 0.62)
        setFrame(NSRect(x: max(area.minX, area.maxX - size.width - cascade),
                        y: max(area.minY, area.maxY - size.height - cascade),
                        width: size.width, height: size.height).integral, display: true)
    }

    override var canBecomeKey: Bool { true }
    func windowWillClose(_ notification: Notification) { owner?.remove(self) }

    // Only the window has a minimum size. Very thin crops stay proportional inside it.
    private func fittedSize(_ factor: CGFloat, area: CGRect, fraction: CGFloat = 1) -> CGSize {
        let maximum = min(area.width / natural.width, area.height / natural.height) * fraction
        let minimum = min(96 / natural.width, 56 / natural.height)
        zoom = min(maximum, max(minimum, factor))
        return CGSize(width: max(76, round(natural.width * zoom)),
                      height: max(40, round(natural.height * zoom)))
    }

    func magnify(by factor: CGFloat, around point: CGPoint? = nil) {
        guard let screen = screen ?? NSScreen.main else { return }
        let area = screen.visibleFrame.insetBy(dx: 8, dy: 8)
        let old = frame
        let size = fittedSize(zoom * factor, area: area)
        let anchor = point ?? CGPoint(x: old.width / 2, y: old.height / 2)
        let x = old.minX + anchor.x * (1 - size.width / old.width)
        let y = old.minY + anchor.y * (1 - size.height / old.height)
        let origin = CGPoint(x: min(area.maxX - size.width, max(area.minX, x.rounded())),
                             y: min(area.maxY - size.height, max(area.minY, y.rounded())))
        setFrame(CGRect(origin: origin, size: size), display: true)
    }

    @objc func resetSize() { magnify(by: 1 / zoom) }
    @objc func copyPin() { owner?.onCopy?(snapshot) }
    @objc func savePin() { owner?.onSave?(snapshot) }

    override func performKeyEquivalent(with event: NSEvent) -> Bool {
        guard event.modifierFlags.intersection([.command, .option, .control, .shift]) == .command
        else { return super.performKeyEquivalent(with: event) }
        switch event.keyCode {
        case 8: copyPin()
        case 1: savePin()
        case 13: close()
        case 29: resetSize()
        case 24: magnify(by: 1.15)
        case 27: magnify(by: 1 / 1.15)
        default: return super.performKeyEquivalent(with: event)
        }
        return true
    }

    override func cancelOperation(_ sender: Any?) { close() }
}

private final class PinView: NSView {
    private var panel: PinPanel? { window as? PinPanel }
    private let controls = NSView()
    private var hover: NSTrackingArea?

    override init(frame: NSRect) {
        super.init(frame: frame)
        setAccessibilityElement(true)
        setAccessibilityRole(.group)
        setAccessibilityLabel("Закреплённый снимок")
        controls.wantsLayer = true
        controls.layer?.backgroundColor = NSColor(white: 0.065, alpha: 0.88).cgColor
        controls.layer?.cornerRadius = 13
        controls.layer?.borderWidth = 0.7
        controls.layer?.borderColor = NSColor.white.withAlphaComponent(0.25).cgColor
        controls.isHidden = true
        addSubview(controls)

        for (x, symbol, label, action) in [
            (2, "doc.on.doc", "Скопировать  ⌘C", #selector(copyImage)),
            (32, "xmark", "Закрыть  Esc", #selector(closeImage))
        ] {
            let icon = NSImage(systemSymbolName: symbol, accessibilityDescription: label) ?? NSImage()
            let button = NSButton(image: icon, target: self, action: action)
            button.frame = NSRect(x: x, y: 1, width: 28, height: 24)
            button.isBordered = false
            button.contentTintColor = .white
            button.symbolConfiguration = .init(pointSize: 12, weight: .semibold)
            button.toolTip = label
            button.setAccessibilityLabel(label)
            controls.addSubview(button)
        }
    }

    required init?(coder: NSCoder) { nil }

    override func layout() {
        super.layout()
        controls.frame = NSRect(x: bounds.width - 69, y: bounds.height - 33, width: 62, height: 26)
    }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        if let hover { removeTrackingArea(hover) }
        let area = NSTrackingArea(rect: .zero, options: [.mouseEnteredAndExited, .activeAlways, .inVisibleRect],
                                  owner: self, userInfo: nil)
        hover = area
        addTrackingArea(area)
        if let window { controls.isHidden = !bounds.contains(convert(window.mouseLocationOutsideOfEventStream, from: nil)) }
    }

    override func mouseEntered(with event: NSEvent) { controls.isHidden = false }
    override func mouseExited(with event: NSEvent) { controls.isHidden = true }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
    override func mouseDown(with event: NSEvent) {
        panel?.makeKeyAndOrderFront(nil)
        if event.clickCount == 2 { panel?.resetSize() }
        else { panel?.performDrag(with: event) }
    }

    override func scrollWheel(with event: NSEvent) {
        guard event.momentumPhase.isEmpty else { return }
        let delta = event.scrollingDeltaY * (event.hasPreciseScrollingDeltas ? 0.006 : 0.09)
        panel?.magnify(by: exp(min(0.4, max(-0.4, delta))), around: event.locationInWindow)
    }

    override func magnify(with event: NSEvent) {
        panel?.magnify(by: 1 + event.magnification, around: event.locationInWindow)
    }

    @objc private func copyImage() { panel?.copyPin() }
    @objc private func closeImage() { panel?.close() }

    override func menu(for event: NSEvent) -> NSMenu? {
        let menu = NSMenu()
        for (label, action, key) in [
            ("Скопировать", #selector(PinPanel.copyPin), "c"),
            ("Сохранить…", #selector(PinPanel.savePin), "s"),
            ("Исходный размер", #selector(PinPanel.resetSize), "0"),
            ("Закрыть", #selector(NSWindow.close), "w")
        ] {
            menu.addItem(withTitle: label, action: action, keyEquivalent: key).target = panel
        }
        return menu
    }

    override func draw(_ dirtyRect: NSRect) {
        guard let image = panel?.snapshot, let context = NSGraphicsContext.current?.cgContext else { return }
        let border = NSBezierPath(roundedRect: bounds.insetBy(dx: 0.5, dy: 0.5), xRadius: 9, yRadius: 9)
        border.addClip()
        NSColor(white: 0.1, alpha: 1).setFill()
        bounds.fill()
        let ratio = min(bounds.width / CGFloat(image.width), bounds.height / CGFloat(image.height))
        let w = CGFloat(image.width) * ratio, h = CGFloat(image.height) * ratio
        context.interpolationQuality = ratio > 2 ? .none : .high
        context.draw(image, in: CGRect(x: (bounds.width - w) / 2, y: (bounds.height - h) / 2, width: w, height: h))
        NSColor.white.withAlphaComponent(0.25).setStroke()
        border.lineWidth = 1.5
        border.stroke()
    }
}
