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

    @discardableResult
    func performAction(_ id: String?) -> Bool {
        switch id {
        case "pinCopy": copyPin()
        case "pinSave": savePin()
        case "pinClose", "pinWindow": close()
        case "pinReset": resetSize()
        case "zoomIn": magnify(by: 1.15)
        case "zoomOut": magnify(by: 1 / 1.15)
        default: return false
        }
        return true
    }

    override func performKeyEquivalent(with event: NSEvent) -> Bool {
        performAction(Bindings.shared.action(event, in: .pin)) || super.performKeyEquivalent(with: event)
    }

    override func keyDown(with event: NSEvent) {
        performAction(Bindings.shared.action(event, in: .pin))
    }

    override func cancelOperation(_ sender: Any?) { close() }
}

private final class PinView: NSView {
    private var panel: PinPanel? { window as? PinPanel }
    private let controls = NSView()
    private var hover: NSTrackingArea?
    private var buttonIDs: [String] = []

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

        updateButtons()
    }

    private func updateButtons() {
        let bindings = Bindings.shared
        let ids = [bindings.pinFirst, bindings.pinSecond].filter { $0 != "none" }
        if ids != buttonIDs {
            controls.subviews.forEach { $0.removeFromSuperview() }
            buttonIDs = ids
            for (offset, id) in ids.enumerated() {
                guard let command = KeyCommand.byID[id] else { continue }
                let icon = NSImage(systemSymbolName: command.symbol, accessibilityDescription: command.label) ?? NSImage()
                let button = NSButton(image: icon, target: self, action: #selector(activateButton(_:)))
                button.identifier = NSUserInterfaceItemIdentifier(id)
                button.frame = NSRect(x: 2 + offset * 30, y: 1, width: 28, height: 24)
                button.isBordered = false
                button.contentTintColor = .white
                button.symbolConfiguration = .init(pointSize: 12, weight: .semibold)
                controls.addSubview(button)
            }
            needsLayout = true
        }
        for (button, id) in zip(controls.subviews, ids) {
            button.toolTip = bindings.help(id)
            button.setAccessibilityLabel(button.toolTip)
        }
    }

    @objc private func activateButton(_ sender: NSButton) {
        panel?.performAction(sender.identifier?.rawValue)
    }

    required init?(coder: NSCoder) { nil }

    override func layout() {
        super.layout()
        let width = CGFloat(buttonIDs.count * 30 + 2)
        controls.frame = NSRect(x: bounds.width - width - 7, y: bounds.height - 33, width: width, height: 26)
    }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        if let hover { removeTrackingArea(hover) }
        let area = NSTrackingArea(rect: .zero, options: [.mouseEnteredAndExited, .activeAlways, .inVisibleRect],
                                  owner: self, userInfo: nil)
        hover = area
        addTrackingArea(area)
        if let window {
            controls.isHidden = buttonIDs.isEmpty || !bounds.contains(convert(window.mouseLocationOutsideOfEventStream, from: nil))
        }
    }

    override func mouseEntered(with event: NSEvent) {
        updateButtons()
        controls.isHidden = buttonIDs.isEmpty
    }
    override func mouseExited(with event: NSEvent) { controls.isHidden = true }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
    override func mouseDown(with event: NSEvent) {
        panel?.makeKeyAndOrderFront(nil)
        if event.clickCount == 2 { panel?.performAction(Bindings.shared.pinDoubleClick) }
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

    override func menu(for event: NSEvent) -> NSMenu? {
        let menu = NSMenu()
        for (id, action) in [
            ("pinCopy", #selector(PinPanel.copyPin)),
            ("pinSave", #selector(PinPanel.savePin)),
            ("pinReset", #selector(PinPanel.resetSize)),
            ("pinWindow", #selector(NSWindow.close))
        ] {
            menu.addItem(withTitle: Bindings.shared.help(id), action: action, keyEquivalent: "").target = panel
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
