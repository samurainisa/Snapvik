import AppKit

enum PaletteAction {
    case tool(MarkTool), color(NSColor), width(CGFloat)
    case undo, redo, copy, save, cancel, pin
}

private enum PaletteItem {
    case command(PaletteAction), color, width

    init?(_ id: String) {
        switch id {
        case "color": self = .color
        case "width": self = .width
        case "undo": self = .command(.undo)
        case "redo": self = .command(.redo)
        case "copy", "confirm", "confirmNum": self = .command(.copy)
        case "save": self = .command(.save)
        case "pin": self = .command(.pin)
        case "cancel", "close": self = .command(.cancel)
        default:
            guard let tool = MarkTool(rawValue: id) else { return nil }
            self = .command(.tool(tool))
        }
    }
}

private final class PaletteButton: NSButton {
    static let mint = NSColor(srgbRed: 0.39, green: 0.95, blue: 0.80, alpha: 1)
    let spec: KeyCommand
    let item: PaletteItem
    private let symbol: String
    private var hoverArea: NSTrackingArea?
    private var hovered = false { didSet { needsDisplay = true } }
    var selected = false {
        didSet {
            if selected != oldValue {
                setAccessibilityValue(selected ? 1 : 0)
                needsDisplay = true
            }
        }
    }
    var swatch: NSColor = .white { didSet { needsDisplay = true } }
    var showingMenu = false { didSet { needsDisplay = true } }

    init(_ item: PaletteItem, _ spec: KeyCommand, help: String) {
        self.item = item
        self.spec = spec
        self.symbol = spec.symbol
        super.init(frame: .zero)
        isBordered = false
        setButtonType(.momentaryChange)
        title = ""
        toolTip = help
        setAccessibilityLabel(spec.label)
        setAccessibilityHelp(toolTip)
        focusRingType = .exterior
    }

    required init?(coder: NSCoder) { fatalError("Programmatic view") }

    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        if let hoverArea { removeTrackingArea(hoverArea) }
        let area = NSTrackingArea(rect: .zero, options: [.mouseEnteredAndExited, .activeAlways, .inVisibleRect],
                                  owner: self, userInfo: nil)
        addTrackingArea(area)
        hoverArea = area
        hovered = window.map { bounds.contains(convert($0.mouseLocationOutsideOfEventStream, from: nil)) } ?? false
    }

    override func mouseEntered(with event: NSEvent) { hovered = true }
    override func mouseExited(with event: NSEvent) { hovered = false }

    private var shape: NSBezierPath {
        NSBezierPath(roundedRect: bounds.insetBy(dx: 1, dy: 0), xRadius: 9, yRadius: 9)
    }

    override func drawFocusRingMask() { shape.fill() }

    override func draw(_ dirtyRect: NSRect) {
        let pressed = isEnabled && (isHighlighted || showingMenu)
        let hot = hovered && isEnabled
        let copy: Bool
        if case .command(.copy) = item { copy = true } else { copy = false }
        let labeled = copy && bounds.width > 70
        let ink = NSColor(srgbRed: 0.03, green: 0.14, blue: 0.14, alpha: 1)
        let foreground = selected || copy ? ink : NSColor(white: 1, alpha: isEnabled ? 0.94 : 0.30)
        if selected || copy {
            let mint = PaletteButton.mint
            let fill = mint.blended(withFraction: pressed ? 0.17 : (hot ? 0.20 : 0), of: pressed ? .black : .white)
            (fill ?? mint).setFill()
            shape.fill()
        } else if hot || pressed {
            NSColor(white: 1, alpha: pressed ? 0.20 : 0.12).setFill()
            shape.fill()
        }

        let center = NSPoint(x: labeled ? 19 : bounds.midX, y: bounds.midY)
        if case .color = item {
            Self.drawSwatch(swatch, center: center, diameter: 18)
            return
        }
        let configuration = NSImage.SymbolConfiguration(pointSize: 14.5, weight: .medium)
            .applying(.init(paletteColors: [foreground]))
        if let glyph = NSImage(systemSymbolName: symbol, accessibilityDescription: nil)?
            .withSymbolConfiguration(configuration) {
            let rect = NSRect(x: center.x - glyph.size.width / 2, y: center.y - glyph.size.height / 2,
                              width: glyph.size.width, height: glyph.size.height)
            glyph.draw(in: backingAlignedRect(rect, options: [.alignMinXNearest, .alignMinYNearest,
                                                              .alignMaxXNearest, .alignMaxYNearest]),
                       from: .zero, operation: .sourceOver, fraction: 1, respectFlipped: true, hints: nil)
        }
        if labeled {
            let label = "Копировать" as NSString
            let attrs: [NSAttributedString.Key: Any] = [
                .font: NSFont.systemFont(ofSize: 12.5, weight: .semibold), .foregroundColor: ink
            ]
            label.draw(at: NSPoint(x: 33, y: round((bounds.height - label.size(withAttributes: attrs).height) / 2)),
                       withAttributes: attrs)
        }
    }

    static func drawSwatch(_ color: NSColor, center: NSPoint, diameter: CGFloat) {
        let rect = NSRect(x: center.x - diameter / 2, y: center.y - diameter / 2,
                          width: diameter, height: diameter)
        NSColor.white.withAlphaComponent(0.7).setFill()
        NSBezierPath(ovalIn: rect).fill()
        NSColor.black.withAlphaComponent(0.8).setFill()
        NSBezierPath(ovalIn: rect.insetBy(dx: 1, dy: 1)).fill()
        color.setFill()
        NSBezierPath(ovalIn: rect.insetBy(dx: 2, dy: 2)).fill()
    }
}

final class Palette: NSView {
    var onAction: ((PaletteAction) -> Void)?
    private var color: NSColor = .white
    private var strokeWidth: CGFloat = 3
    private var separators: [NSRect] = []
    private var groups = [[PaletteButton]]()
    private let bindings: Bindings
    var isEmpty: Bool { groups.isEmpty }

    init(bindings: Bindings? = nil) {
        self.bindings = bindings ?? .shared
        super.init(frame: .zero)
        appearance = NSAppearance(named: .darkAqua)
        wantsLayer = true
        layer?.shadowOpacity = 0.32
        layer?.shadowRadius = 9
        layer?.shadowOffset = CGSize(width: 0, height: -3)
        setAccessibilityElement(true)
        setAccessibilityRole(.toolbar)
        setAccessibilityLabel("Разметка снимка")
        for id in self.bindings.visible {
            guard let spec = KeyCommand.byID[id], let item = PaletteItem(id) else { continue }
            let button = PaletteButton(item, spec, help: self.bindings.help(spec.id))
            if let last = groups.last?.last, last.spec.group == spec.group {
                groups[groups.count - 1].append(button)
            } else {
                groups.append([button])
            }
            button.target = self
            button.action = #selector(activate(_:))
            addSubview(button)
        }
        fit(maxWidth: 800)
    }

    required init?(coder: NSCoder) { fatalError("Programmatic view") }

    override func resetCursorRects() { addCursorRect(bounds, cursor: .arrow) }

    // Consume presses between tools so they cannot start drawing underneath.
    override func mouseDown(with event: NSEvent) {}
    override func mouseDragged(with event: NSEvent) {}
    override func mouseUp(with event: NSEvent) {}

    func update(tool: MarkTool, color: NSColor, width: CGFloat, canUndo: Bool, canRedo: Bool) {
        self.color = color
        strokeWidth = width
        for button in groups.joined() {
            switch button.item {
            case .command(.tool(let candidate)): button.selected = candidate == tool
            case .command(.undo): button.isEnabled = canUndo
            case .command(.redo): button.isEnabled = canRedo
            case .color: button.swatch = color
            case .width: button.setAccessibilityValue("\(Int(width))")
            default: break
            }
        }
    }

    @discardableResult
    func fit(maxWidth: CGFloat) -> CGSize {
        let padding: CGFloat = 6, height: CGFloat = 32, gap: CGFloat = 11
        let buttons = groups.flatMap { $0 }
        if buttons.isEmpty { setFrameSize(.zero); return .zero }
        let available = max(34, floor(maxWidth) - 2 * padding)
        let basicWidth = CGFloat(buttons.count) * 34 + CGFloat(groups.count - 1) * gap
        let extraLabelWidth: CGFloat = 88
        let useLabel = available >= basicWidth + extraLabelWidth
        let buttonWidth: CGFloat = available < basicWidth ? 32 : 34
        // When controls wrap, put all drawing tools on the first row and actions below.
        let twoRows = available < CGFloat(buttons.count) * buttonWidth + CGFloat(groups.count - 1) * gap
        var rows: [[(PaletteButton, CGFloat, CGFloat, Bool)]] = [[]]
        var lengths: [CGFloat] = [0]
        for (groupIndex, group) in groups.enumerated() {
            if twoRows && groupIndex == 1 && rows.count == 1 {
                rows.append([])
                lengths.append(0)
            }
            for (index, button) in group.enumerated() {
                var width = buttonWidth
                if case .command(.copy) = button.item, useLabel { width += extraLabelWidth }
                let space = index == 0 ? gap : 0
                let remaining = index == 0 ? CGFloat(group.count - 1) * buttonWidth : 0
                let reserve = min(available, width + remaining)
                if lengths[rows.count - 1] + space + reserve > available && !rows[rows.count - 1].isEmpty {
                    rows.append([])
                    lengths.append(0)
                }
                let row = rows.count - 1
                let divider = index == 0 && !rows[row].isEmpty
                let x = lengths[row] + (divider ? gap : 0)
                rows[row].append((button, x, width, divider))
                lengths[row] = x + width
            }
        }
        let longest = lengths.max() ?? 0
        let size = CGSize(width: longest + padding * 2, height: padding * 2 + CGFloat(rows.count) * (height + 4) - 4)
        setFrameSize(size)
        layer?.shadowPath = CGPath(roundedRect: bounds, cornerWidth: 15, cornerHeight: 15, transform: nil)
        separators.removeAll()
        for (row, entries) in rows.enumerated() {
            let inset = padding + floor((longest - lengths[row]) / 2)
            let y = size.height - padding - height - CGFloat(row) * (height + 4)
            for (button, offset, width, divider) in entries {
                let x = inset + offset
                button.frame = NSRect(x: x, y: y, width: width, height: height)
                if divider { separators.append(NSRect(x: x - 6, y: y + 6, width: 1, height: height - 12)) }
            }
        }
        needsDisplay = true
        return size
    }

    override func draw(_ dirtyRect: NSRect) {
        let outline = NSBezierPath(roundedRect: bounds.insetBy(dx: 0.5, dy: 0.5), xRadius: 15, yRadius: 15)
        let alpha: CGFloat = NSWorkspace.shared.accessibilityDisplayShouldReduceTransparency ? 1 : 0.96
        NSColor(srgbRed: 0.105, green: 0.115, blue: 0.13, alpha: alpha).setFill()
        outline.fill()
        NSColor(white: 1, alpha: 0.17).setStroke()
        outline.stroke()
        NSColor(white: 1, alpha: 0.16).setFill()
        separators.forEach { $0.fill() }
    }

    @objc private func activate(_ sender: PaletteButton) {
        trigger(sender.spec.id, anchor: sender.frame.origin, in: self)
    }

    /// Keep a keyboard route to controls removed from the visible palette.
    func trigger(_ id: String, anchor: CGPoint, in view: NSView) {
        guard let item = PaletteItem(id) else { return }
        if case .command(let action) = item {
            onAction?(action)
            return
        }
        let button = groups.joined().first { $0.spec.id == id }
        let origin = isHidden ? nil : button?.frame.origin
        button?.showingMenu = true
        defer { button?.showingMenu = false }
        let at = origin.map { CGPoint(x: $0.x, y: -4) } ?? anchor
        choices(for: item).popUp(positioning: nil, at: at, in: origin == nil ? view : self)
    }

    private func choices(for item: PaletteItem) -> NSMenu {
        let menu = NSMenu()
        switch item {
        case .command: break
        case .color:
            let swatches: [(String, NSColor)] = [
                ("Красный", .systemRed), ("Оранжевый", .systemOrange), ("Жёлтый", .systemYellow),
                ("Зелёный", .systemGreen), ("Мятный", PaletteButton.mint), ("Голубой", .systemCyan),
                ("Синий", .systemBlue), ("Фиолетовый", .systemPurple), ("Розовый", .systemPink),
                ("Белый", .white), ("Чёрный", .black)
            ]
            for (title, tint) in swatches {
                let item = menu.addItem(withTitle: title, action: #selector(chooseColor(_:)), keyEquivalent: "")
                item.target = self
                item.representedObject = tint
                item.state = tint.isEqual(color) ? .on : .off
                item.image = NSImage(size: NSSize(width: 18, height: 18), flipped: false) { rect in
                    PaletteButton.drawSwatch(tint, center: CGPoint(x: rect.midX, y: rect.midY), diameter: 17)
                    return true
                }
            }
        case .width:
            for width in [2, 3, 5, 8, 12] {
                let item = menu.addItem(withTitle: "\(width) пт", action: #selector(chooseWidth(_:)), keyEquivalent: "")
                item.target = self
                item.representedObject = NSNumber(value: width)
                item.state = strokeWidth == CGFloat(width) ? .on : .off
                item.image = NSImage(size: NSSize(width: 42, height: 16), flipped: false) { frame in
                    let radius = CGFloat(width) / 2
                    NSColor.labelColor.setFill()
                    NSBezierPath(roundedRect: frame.insetBy(dx: 1, dy: 8 - radius),
                                 xRadius: radius, yRadius: radius).fill()
                    return true
                }
            }
        }
        return menu
    }

    /// The context menu is always reachable, even when every button is hidden.
    func contextMenu(hasSelection: Bool) -> NSMenu {
        let menu = NSMenu()
        var last: Int?
        for spec in KeyCommand.toolbar where hasSelection || spec.id == "cancel" {
            guard let item = PaletteItem(spec.id) else { continue }
            if let last, last != spec.group { menu.addItem(.separator()) }
            last = spec.group
            let row = NSMenuItem(title: bindings.help(spec.id), action: nil, keyEquivalent: "")
            row.image = NSImage(systemSymbolName: spec.symbol, accessibilityDescription: nil)
            switch item {
            case .command:
                row.representedObject = spec.id
                row.target = self
                row.action = #selector(menuCommand(_:))
            case .color, .width: row.submenu = choices(for: item)
            }
            menu.addItem(row)
        }
        return menu
    }

    @objc private func menuCommand(_ sender: NSMenuItem) {
        guard let id = sender.representedObject as? String else { return }
        trigger(id, anchor: .zero, in: self)
    }

    @objc private func chooseColor(_ item: NSMenuItem) {
        if let selected = item.representedObject as? NSColor { onAction?(.color(selected)) }
    }

    @objc private func chooseWidth(_ item: NSMenuItem) {
        if let width = item.representedObject as? NSNumber { onAction?(.width(CGFloat(width.doubleValue))) }
    }
}
