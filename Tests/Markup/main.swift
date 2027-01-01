import AppKit

// Synthetic images only. Tests never capture the screen or touch the clipboard.
func check(_ condition: Bool, _ message: @autoclosure () -> String, line: Int = #line) {
    guard condition else {
        fputs("FAIL Tests/Markup/main.swift:\(line) — \(message())\n", stderr)
        exit(1)
    }
}

func bitmap(width: Int, height: Int) -> CGContext {
    CGContext(data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: 0,
              space: CGColorSpace(name: CGColorSpace.sRGB)!,
              bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
}

typealias RGBA = SIMD4<UInt8>
let white = RGBA(255, 255, 255, 255)
let blue = RGBA(0, 0, 255, 255)
let black = RGBA(0, 0, 0, 255)

struct Pixels {
    let bitmapContext: CGContext

    init(_ image: CGImage?) {
        check(image != nil, "Expected an exported image")
        let image = image!
        bitmapContext = bitmap(width: image.width, height: image.height)
        bitmapContext.draw(image, in: CGRect(x: 0, y: 0, width: image.width, height: image.height))
    }

    var width: Int { bitmapContext.width }
    var height: Int { bitmapContext.height }

    // Test coordinates are bottom-left based, matching the editor.
    subscript(x: Int, y: Int) -> RGBA {
        check((0..<width).contains(x) && (0..<height).contains(y), "Pixel out of bounds")
        let offset = (height - 1 - y) * bitmapContext.bytesPerRow + x * 4
        return bitmapContext.data!.loadUnaligned(fromByteOffset: offset, as: RGBA.self)
    }
}

let canvas = CGSize(width: 400, height: 280)
let source: CGImage = {
    let context = bitmap(width: 800, height: 560)
    context.setFillColor(NSColor.white.cgColor)
    context.fill(CGRect(x: 0, y: 0, width: 800, height: 560))
    context.setFillColor(NSColor(srgbRed: 0, green: 0, blue: 1, alpha: 1).cgColor)
    context.fill(CGRect(x: 0, y: 280, width: 800, height: 280))
    return context.makeImage()!
}()

let selection = CGRect(x: 12.5, y: 120, width: 64.5, height: 30)
let redaction = Mark(tool: .redact, points: [CGPoint(x: 21.1, y: 145.2), CGPoint(x: 12.6, y: 126.1)],
                     color: .red, width: 3)

func testCrop() {
    let markup = Markup()
    let reversed = CGRect(x: 77, y: 150, width: -64.5, height: -30)
    for rect in [selection, reversed] {
        let crop = Pixels(markup.export(image: source, canvas: canvas, selection: rect))
        check(crop.width == 129 && crop.height == 60, "Unexpected Retina crop size")
        check(crop[0, 39] == white && crop[0, 40] == blue, "Incorrect crop origin or orientation")
    }
    let partial = CGRect(x: -10.7, y: 70.8, width: 24, height: 32.7)
    let clipped = Pixels(markup.export(image: source, canvas: canvas, selection: partial))
    check(clipped.width == 27 && clipped.height == 66, "Clip to the canvas and round outwards")
    let outside = CGRect(x: -100, y: 0, width: 30, height: 30)
    for rect in [CGRect.zero, outside] {
        check(markup.export(image: source, canvas: canvas, selection: rect) == nil, "Empty crop")
    }
    check(markup.export(image: source, canvas: .zero, selection: selection) == nil, "Empty canvas")
    print("PASS Retina crops, reversed drags, clipping and empty selections")
}

func testRedaction() {
    let markup = Markup()
    markup.append(redaction)
    let crop = Pixels(markup.export(image: source, canvas: canvas, selection: selection))
    check(crop.width == 129 && crop.height == 60, "Marks changed the crop size")
    // Local bounds in pixels are x = 0.2...17.2 and y = 12.2...50.4.
    for y in 0..<crop.height {
        for x in 0..<crop.width {
            let covered = x < 18 && (12...50).contains(y)
            let expected = covered ? black : (y < 40 ? white : blue)
            check(crop[x, y] == expected, "Incorrect redaction or changed source at (\(x), \(y))")
        }
    }
    let fractional = CGSize(width: 523, height: 375)
    let full = Pixels(markup.export(image: source, canvas: fractional,
                                    selection: CGRect(origin: .zero, size: fractional)))
    check(full.width == source.width && full.height == source.height, "Fractional scale changed size")
    check(full[799, 279] == white && full[799, 280] == blue, "Resampled untouched image pixels")
    print("PASS Opaque redaction through fractional edges and preservation of surrounding pixels")
}

func testHistory() {
    let markup = Markup()
    markup.undo()
    markup.redo()
    markup.append(Mark(tool: .select, points: [.zero], color: .red, width: 3))
    markup.append(Mark(tool: .pen, points: [], color: .red, width: 3))
    check(!markup.canUndo && !markup.canRedo && markup.nextNumber == 1, "Expected empty history")
    markup.append(redaction)
    markup.append(Mark(tool: .number, points: [.zero], color: .red, width: 3, number: markup.nextNumber))
    check(markup.nextNumber == 2, "Numbering did not advance")
    markup.clear()
    check(markup.marks.isEmpty && markup.nextNumber == 1, "Clear did not reset numbering")
    markup.undo()
    check(markup.marks.map(\.tool) == [.redact, .number] && markup.nextNumber == 2, "Undo clear")
    markup.undo()
    check(markup.marks.count == 1 && markup.nextNumber == 1, "Undo numbered mark")
    markup.undo()
    check(!markup.canUndo && markup.canRedo, "Undo all")
    for _ in 0..<3 { markup.redo() }
    check(markup.canUndo && !markup.canRedo && markup.marks.isEmpty, "Redo through clear")
    markup.undo()
    markup.undo()
    markup.append(redaction)
    check(!markup.canRedo && markup.marks.count == 2 && markup.nextNumber == 1, "Branch after undo")
    print("PASS Undo, redo, clear, history branching and numbering")
}

func testTools() {
    let area = CGRect(x: 0, y: 0, width: 90, height: 80)
    let points = [CGPoint(x: 20, y: 20), CGPoint(x: 60, y: 50)]
    for tool in MarkTool.allCases where tool != .select {
        let markup = Markup()
        markup.append(Mark(tool: tool, points: points, color: .red, width: 3, text: "Тест"))
        let previous = NSGraphicsContext.current
        let image = Pixels(markup.export(image: source, canvas: canvas, selection: area))
        check(NSGraphicsContext.current === previous, "Changed drawing context after \(tool)")
        let visible = (0..<image.height).contains { y in
            (0..<image.width).contains { x in image[x, y] != white }
        }
        check(visible, "No visible pixels from \(tool)")
    }
    print("PASS All annotation tools render and restore the drawing context")
}

testCrop()
testRedaction()
testHistory()
testTools()
