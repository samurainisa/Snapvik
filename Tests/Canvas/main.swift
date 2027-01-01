import AppKit
import Carbon.HIToolbox

func check(_ condition: Bool, _ message: @autoclosure () -> String, line: Int = #line) {
    guard condition else {
        fputs("FAIL Tests/Canvas/main.swift:\(line) — \(message())\n", stderr)
        exit(1)
    }
}

// Dispatch in-process NSEvents to an unordered window. No capture, event posting,
// clipboard access, save panel or visible pins are necessary.
final class Editor {
    let canvas: Canvas
    let window: OverlayWindow
    let palette: Palette
    var results: [(Output, CGImage)] = []
    var cancelled = false

    init(quick: Bool = false, full: Bool = false, imageSize: CGSize? = nil) {
        let size = CGSize(width: 800, height: 500)
        let extent = imageSize ?? size
        let image = CGContext(data: nil, width: Int(extent.width * 2), height: Int(extent.height * 2),
                              bitsPerComponent: 8, bytesPerRow: 0, space: CGColorSpace(name: CGColorSpace.sRGB)!,
                              bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
        image.setFillColor(NSColor.white.cgColor)
        image.fill(CGRect(origin: .zero, size: CGSize(width: image.width, height: image.height)))
        // Two one-pixel registration marks let us verify keyboard nudges.
        image.setFillColor(NSColor.black.cgColor)
        for x in [200, 211] { image.fill(CGRect(x: x, y: 0, width: 1, height: image.height)) }
        canvas = Canvas(image: image.makeImage()!, size: size, imageSize: imageSize, full: full, quick: quick)
        palette = canvas.subviews.compactMap { $0 as? Palette }.first!
        window = OverlayWindow(screen: NSScreen.main!, canvas: canvas)
        window.setFrame(CGRect(origin: CGPoint(x: -50000, y: -50000), size: size), display: false)
        window.makeFirstResponder(canvas)
        canvas.onResult = { [weak self] operation, image in self?.results.append((operation, image)) }
        canvas.onError = { check(false, $0.localizedDescription) }
        canvas.onCancel = { [weak self] in self?.cancelled = true }
        check(!window.isVisible, "Test window became visible")
    }

    deinit { window.close() }

    func mouse(_ type: NSEvent.EventType, _ x: CGFloat, _ y: CGFloat,
               flags: NSEvent.ModifierFlags = [], clicks: Int = 1) {
        let location = canvas.convert(CGPoint(x: x, y: y), to: nil)
        let event = NSEvent.mouseEvent(with: type, location: location, modifierFlags: flags,
                                       timestamp: ProcessInfo.processInfo.systemUptime,
                                       windowNumber: window.windowNumber, context: nil,
                                       eventNumber: 1, clickCount: clicks, pressure: 1)!
        switch type {
        case .leftMouseDown: canvas.mouseDown(with: event)
        case .leftMouseDragged: canvas.mouseDragged(with: event)
        case .leftMouseUp: canvas.mouseUp(with: event)
        case .mouseMoved: canvas.mouseMoved(with: event)
        default: check(false, "Unexpected mouse event")
        }
        check(!window.isVisible, "Synthetic event showed the window")
    }

    func drag(_ x: CGFloat, _ y: CGFloat, to endX: CGFloat, _ endY: CGFloat,
              flags: NSEvent.ModifierFlags = []) {
        mouse(.leftMouseDown, x, y, flags: flags)
        mouse(.leftMouseDragged, endX, endY, flags: flags)
        mouse(.leftMouseUp, endX, endY, flags: flags)
    }

    func keyEvent(_ code: Int, _ flags: NSEvent.ModifierFlags) -> NSEvent {
        NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: flags,
                         timestamp: ProcessInfo.processInfo.systemUptime,
                         windowNumber: window.windowNumber, context: nil,
                         characters: "", charactersIgnoringModifiers: "",
                         isARepeat: false, keyCode: UInt16(code))!
    }

    func key(_ code: Int, _ flags: NSEvent.ModifierFlags = []) {
        let event = keyEvent(code, flags)
        if flags.contains(.command) {
            check(window.performKeyEquivalent(with: event), "Unhandled command key \(code)")
        } else {
            canvas.keyDown(with: event)
        }
    }

    func button(_ label: String) -> NSButton {
        let button = palette.subviews.compactMap { $0 as? NSButton }.first { $0.accessibilityLabel() == label }
        check(button != nil, "Missing accessible palette button \(label)")
        return button!
    }

    @discardableResult
    func expect(_ operation: Output, _ width: Int, _ height: Int, line: Int = #line) -> CGImage {
        check(results.count == 1, "Expected one \(operation) callback, received \(results.count)", line: line)
        let (actual, image) = results.removeFirst()
        check(operation == actual, "Expected \(operation), got \(actual)", line: line)
        check(image.width == width && image.height == height,
              "Expected \(width)×\(height), got \(image.width)×\(image.height)", line: line)
        return image
    }

    func copyIsBlack(at x: Int) -> Bool {
        key(kVK_ANSI_C, .command)
        let image = expect(.copy, 720, 440)
        let color = NSBitmapImageRep(cgImage: image).colorAt(x: x, y: image.height / 2)!
        return color.usingColorSpace(.sRGB)!.redComponent < 0.1
    }
}

func testSelection() {
    let editor = Editor()
    check(editor.palette.isHidden, "Palette visible before selection")
    editor.key(kVK_ANSI_C, .command)
    check(editor.results.isEmpty, "Copied an empty selection")
    editor.drag(460, 380, to: 100, 160)
    check(!editor.palette.isHidden && editor.canvas.bounds.contains(editor.palette.frame), "Palette off canvas")
    editor.key(kVK_Tab)
    check(editor.palette.isHidden, "Tab did not hide controls")
    editor.key(kVK_Tab)
    check(!editor.palette.isHidden, "Tab did not restore controls")
    check(editor.copyIsBlack(at: 0), "Reverse drag lost the left edge")
    editor.key(kVK_RightArrow)
    check(!editor.copyIsBlack(at: 0), "Expected a one-pixel nudge")
    editor.key(kVK_RightArrow, .shift)
    check(editor.copyIsBlack(at: 0), "Expected a ten-pixel nudge")
    editor.drag(300, 240, to: 314.5, 250)
    editor.drag(480, 390, to: 540, 410)
    editor.key(kVK_ANSI_S, .command)
    editor.expect(.save, 840, 480)
    editor.key(kVK_ANSI_P, .command)
    editor.expect(.pin, 840, 480)
    editor.mouse(.leftMouseDown, 300, 240, clicks: 2)
    editor.expect(.copy, 840, 480)
    editor.key(kVK_ANSI_A, .command)
    editor.key(kVK_Return)
    editor.expect(.copy, 1600, 1000)
    editor.key(kVK_Escape)
    check(editor.cancelled, "Escape did not cancel")
    print("PASS Selection, keyboard nudges, move, resize, full image, copy, save, pin and cancel")
}

func testAnnotation() {
    let editor = Editor()
    editor.drag(100, 160, to: 460, 380)
    check(!editor.button("Отменить").isEnabled, "Undo enabled before drawing")
    editor.key(kVK_ANSI_X)
    editor.drag(200, 220, to: 300, 320)
    check(editor.copyIsBlack(at: 300), "Redaction missing from copied image")
    editor.key(kVK_ANSI_Z, .command)
    check(!editor.copyIsBlack(at: 300), "Undo did not remove the redaction")
    editor.key(kVK_ANSI_Z, [.command, .shift])
    check(editor.copyIsBlack(at: 300), "Redo did not restore the redaction")
    editor.key(kVK_Delete)
    check(!editor.copyIsBlack(at: 300), "Delete did not clear the annotations")
    editor.button("Отменить").performClick(nil)
    check(editor.copyIsBlack(at: 300), "Toolbar undo did not restore cleared marks")
    editor.button("Закрепить поверх окон").performClick(nil)
    editor.expect(.pin, 720, 440)
    editor.button("Сохранить").performClick(nil)
    editor.expect(.save, 720, 440)
    editor.button("Копировать").performClick(nil)
    editor.expect(.copy, 720, 440)
    editor.button("Закрыть").performClick(nil)
    check(editor.cancelled, "Toolbar close did not cancel")
    print("PASS Annotation export, undo, redo, clear and accessible toolbar actions")
}

func testText() {
    let editor = Editor()
    editor.drag(100, 160, to: 460, 380)
    editor.key(kVK_ANSI_T)
    for cancel in [true, false] {
        editor.mouse(.leftMouseDown, 200, 250)
        editor.mouse(.leftMouseUp, 200, 250)
        guard let field = editor.canvas.subviews.compactMap({ $0 as? NSTextField }).first else {
            return check(false, "Text tool did not present an editor")
        }
        let copy = editor.keyEvent(kVK_ANSI_C, .command)
        check(!editor.canvas.handleCommand(copy) && editor.results.isEmpty, "Copy interrupted text input")
        let command = cancel ? #selector(NSResponder.cancelOperation(_:)) : #selector(NSResponder.insertNewline(_:))
        field.stringValue = "Заметка"
        let textView = field.currentEditor() as? NSTextView ?? NSTextView()
        check(editor.canvas.control(field, textView: textView, doCommandBy: command), "Text command ignored")
        check(field.superview == nil && !editor.cancelled, "Text editor did not close cleanly")
        check(editor.button("Отменить").isEnabled == !cancel, "Incorrect text history")
    }
    editor.key(kVK_Return)
    editor.expect(.copy, 720, 440)
    print("PASS Text entry, shortcut ownership, cancellation and commit")
}

func testModes() {
    let quick = Editor(quick: true)
    quick.mouse(.leftMouseDown, 150, 100)
    quick.mouse(.leftMouseUp, 150, 100)
    check(quick.results.isEmpty, "Quick copy accepted a zero-size selection")
    quick.drag(150, 100, to: 380, 250, flags: .shift)
    quick.expect(.copy, 300, 300)

    let display = Editor()
    display.key(kVK_Space)
    display.key(kVK_ANSI_KeypadEnter)
    display.expect(.copy, 1600, 1000)

    let centered = Editor(full: true, imageSize: CGSize(width: 275, height: 190))
    centered.key(kVK_Return)
    centered.expect(.copy, 550, 380)

    let picker = Editor()
    var picked: CGPoint?
    picker.canvas.pickWindow = { picked = $0 }
    picker.canvas.windowFrame = { _ in CGRect(x: 120, y: 80, width: 300, height: 160) }
    picker.mouse(.mouseMoved, 150, 110)
    picker.mouse(.leftMouseDown, 150, 110)
    check(picked == CGPoint(x: 150, y: 110) && picker.results.isEmpty && picker.palette.isHidden,
          "Window picker did not route the click to the requested point")
    print("PASS Quick square crop, space, centered image and window picker")
}

let app = NSApplication.shared
app.setActivationPolicy(.prohibited)
check(NSScreen.main != nil, "Canvas tests require a macOS desktop session")
let initialCursor = NSCursor.current
testSelection()
testAnnotation()
testText()
testModes()
initialCursor.set()
