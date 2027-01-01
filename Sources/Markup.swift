import AppKit

enum MarkTool: String, CaseIterable {
    case select, pen, line, arrow, box, highlight, text, redact, number
}

/// Coordinates are absolute, in the unflipped capture view's logical points.
struct Mark {
    let tool: MarkTool
    var points: [CGPoint]
    let color: NSColor
    let width: CGFloat
    let text: String
    let number: Int

    init(tool: MarkTool, points: [CGPoint], color: NSColor, width: CGFloat,
         text: String = "", number: Int = 1) {
        self.tool = tool
        self.points = points
        self.color = color
        self.width = max(0.5, width)
        self.text = text
        self.number = number
    }

    func draw() {
        guard let context = NSGraphicsContext.current?.cgContext,
              let start = points.first, let end = points.last else { return }
        context.saveGState()
        defer { context.restoreGState() }
        context.setLineCap(.round)
        context.setLineJoin(.round)
        context.setLineWidth(width)
        context.setStrokeColor(color.cgColor)
        context.setFillColor(color.cgColor)
        let rect = CGRect(x: start.x, y: start.y, width: end.x - start.x,
                          height: end.y - start.y).standardized
        switch tool {
        case .select:
            break
        case .pen:
            drawPen(in: context, start: start, end: end)
        case .line:
            context.move(to: start)
            context.addLine(to: end)
            context.strokePath()
        case .arrow:
            drawArrow(in: context, from: start, to: end)
        case .box:
            context.stroke(rect)
        case .highlight:
            context.setFillColor(color.withAlphaComponent(0.36).cgColor)
            context.fill(rect)
        case .redact:
            // Cover every touched device pixel, including fractional edge pixels.
            guard !rect.isEmpty else { return }
            let pixels = context.convertToDeviceSpace(rect).integral
            context.setShouldAntialias(false)
            context.setBlendMode(.copy)
            context.setFillColor(NSColor.black.cgColor)
            context.fill(context.convertToUserSpace(pixels))
        case .text:
            drawText(at: start)
        case .number:
            drawNumber(in: context, at: start)
        }
    }

    private func drawPen(in context: CGContext, start: CGPoint, end: CGPoint) {
        if points.count == 1 {
            context.fillEllipse(in: CGRect(x: start.x - width / 2, y: start.y - width / 2,
                                           width: width, height: width))
            return
        }
        context.move(to: start)
        for i in 1..<(points.count - 1) {
            let p = points[i], q = points[i + 1]
            context.addQuadCurve(to: CGPoint(x: (p.x + q.x) / 2, y: (p.y + q.y) / 2),
                                 control: p)
        }
        context.addLine(to: end)
        context.strokePath()
    }

    private func drawArrow(in context: CGContext, from start: CGPoint, to end: CGPoint) {
        let dx = end.x - start.x, dy = end.y - start.y
        let length = hypot(dx, dy)
        guard length > 0 else { return }
        let head = min(length, max(10, width * 4.5))
        let wing = head * 0.46
        context.translateBy(x: end.x, y: end.y)
        context.rotate(by: atan2(dy, dx))
        context.setLineWidth(min(width, head * 0.32))
        context.move(to: CGPoint(x: -length, y: 0))
        context.addLine(to: CGPoint(x: -head * 0.64, y: 0))
        context.strokePath()
        context.move(to: .zero)
        context.addLine(to: CGPoint(x: -head, y: wing))
        context.addLine(to: CGPoint(x: -head * 0.78, y: 0))
        context.addLine(to: CGPoint(x: -head, y: -wing))
        context.closePath()
        context.fillPath()
    }

    /// Choose the higher contrast of black and white using relative luminance.
    private var contrastingInk: NSColor {
        guard let rgb = color.usingColorSpace(.sRGB) else { return .white }
        func linear(_ c: CGFloat) -> CGFloat {
            c <= 0.04045 ? c / 12.92 : pow((c + 0.055) / 1.055, 2.4)
        }
        let luminance = 0.2126 * linear(rgb.redComponent) + 0.7152 * linear(rgb.greenComponent)
            + 0.0722 * linear(rgb.blueComponent)
        return luminance > 0.179 ? .black : .white
    }

    private func drawText(at anchor: CGPoint) {
        let font = NSFont.systemFont(ofSize: max(16, 13 + width * 2), weight: .semibold)
        // Paint a halo first so a fine glyph keeps its full colored stroke.
        let label = text as NSString
        label.draw(at: anchor, withAttributes: [
            .font: font, .strokeColor: contrastingInk.withAlphaComponent(0.86), .strokeWidth: 10
        ])
        label.draw(at: anchor, withAttributes: [.font: font, .foregroundColor: color])
    }

    private func drawNumber(in context: CGContext, at center: CGPoint) {
        let font = NSFont.monospacedDigitSystemFont(ofSize: max(13, 10 + width), weight: .bold)
        let label = NSAttributedString(string: String(number), attributes: [
            .font: font, .foregroundColor: contrastingInk
        ])
        let size = label.size()
        let diameter = max(size.width + 10, size.height + 8)
        let circle = CGRect(x: center.x - diameter / 2, y: center.y - diameter / 2,
                            width: diameter, height: diameter)
        context.fillEllipse(in: circle)
        context.setStrokeColor(contrastingInk.withAlphaComponent(0.8).cgColor)
        context.setLineWidth(1.25)
        context.strokeEllipse(in: circle)
        label.draw(at: CGPoint(x: center.x - size.width / 2, y: center.y - size.height / 2))
    }
}

final class Markup {
    private enum Change {
        case add(Mark)
        case clear([Mark])
    }

    private var past: [Change] = []
    private var future: [Change] = []
    private(set) var marks: [Mark] = []
    var canUndo: Bool { !past.isEmpty }
    var canRedo: Bool { !future.isEmpty }
    var nextNumber: Int { (marks.last { $0.tool == .number }?.number ?? 0) + 1 }

    func append(_ mark: Mark) {
        guard mark.tool != .select, !mark.points.isEmpty else { return }
        marks.append(mark)
        past.append(.add(mark))
        future.removeAll()
    }

    func clear() {
        guard !marks.isEmpty else { return }
        past.append(.clear(marks))
        marks = []
        future.removeAll()
    }

    func undo() {
        guard let change = past.popLast() else { return }
        switch change {
        case .add: marks.removeLast()
        case .clear(let previous): marks = previous
        }
        future.append(change)
    }

    func redo() {
        guard let change = future.popLast() else { return }
        switch change {
        case .add(let mark): marks.append(mark)
        case .clear: marks = []
        }
        past.append(change)
    }

    func draw(in selection: CGRect) {
        guard let context = NSGraphicsContext.current?.cgContext else { return }
        context.saveGState()
        context.clip(to: selection.standardized)
        for mark in marks { mark.draw() }
        context.restoreGState()
    }

    func export(image: CGImage, canvas: CGSize, selection: CGRect) -> CGImage? {
        guard canvas.width > 0, canvas.height > 0, canvas.width.isFinite, canvas.height.isFinite
        else { return nil }
        let bounds = selection.standardized.intersection(CGRect(origin: .zero, size: canvas))
        guard !bounds.isEmpty else { return nil }
        let sx = CGFloat(image.width) / canvas.width, sy = CGFloat(image.height) / canvas.height
        let frame = CGRect(x: 0, y: 0, width: image.width, height: image.height)
        let pixels = bounds.applying(CGAffineTransform(scaleX: sx, y: sy)).integral.intersection(frame)
        guard !pixels.isEmpty else { return nil }
        // CGImage cropping uses a top-left origin. Drawing uses a bottom-left origin.
        let crop = CGRect(x: pixels.minX, y: CGFloat(image.height) - pixels.maxY,
                          width: pixels.width, height: pixels.height)
        guard let original = image.cropping(to: crop) else { return nil }
        if marks.isEmpty { return original }

        let rgb = image.colorSpace.flatMap { $0.model == .rgb ? $0 : nil }
        guard let output = CGContext(
            data: nil, width: original.width, height: original.height, bitsPerComponent: 8,
            bytesPerRow: 0, space: rgb ?? CGColorSpaceCreateDeviceRGB(),
            bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
        ) else { return nil }
        output.interpolationQuality = .none
        output.draw(original, in: CGRect(origin: .zero, size: pixels.size))
        output.translateBy(x: -pixels.minX, y: -pixels.minY)
        output.scaleBy(x: sx, y: sy)

        let previous = NSGraphicsContext.current
        NSGraphicsContext.current = NSGraphicsContext(cgContext: output, flipped: false)
        defer { NSGraphicsContext.current = previous }
        // The output bitmap already clips to the complete pixel-aligned selection.
        for mark in marks { mark.draw() }
        return output.makeImage()
    }
}
