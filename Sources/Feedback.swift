import AppKit
import SwiftUI

@MainActor
final class Feedback {
    private var hud: NSPanel?
    private var hideTask: Task<Void, Never>?

    func dismiss() {
        hideTask?.cancel()
        hideTask = nil
        hud?.orderOut(nil)
        hud = nil
    }

    func show(_ title: String, symbol: String = "checkmark.circle.fill", screen: NSScreen? = nil, timed: Bool = true) {
        dismiss()
        guard let screen = screen ?? NSScreen.pointed else { return }
        let label = HStack(spacing: 9) {
            Image(systemName: symbol).font(.system(size: 16, weight: .medium))
                .foregroundStyle(Color(red: 0.39, green: 0.95, blue: 0.80))
            Text(title).font(.system(size: 13, weight: .medium)).foregroundStyle(.white)
        }
        .padding(.horizontal, 17).padding(.vertical, 11)
        .background(Color(white: 0.09).opacity(0.96), in: Capsule())
        .overlay(Capsule().strokeBorder(.white.opacity(0.18)))
        .fixedSize()
        let view = NSHostingView(rootView: label)
        let size = view.fittingSize
        let box = NSRect(x: (screen.visibleFrame.midX - size.width / 2).rounded(),
                         y: screen.visibleFrame.minY + 40, width: size.width, height: size.height)
        let panel = NSPanel(contentRect: box, styleMask: [.borderless, .nonactivatingPanel],
                            backing: .buffered, defer: false)
        panel.backgroundColor = .clear
        panel.isOpaque = false
        panel.hasShadow = true
        panel.ignoresMouseEvents = true
        panel.isReleasedWhenClosed = false
        panel.level = .popUpMenu
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .ignoresCycle]
        panel.contentView = view
        panel.orderFrontRegardless()
        hud = panel
        if timed {
            hideTask = Task { [weak self] in
                try? await Task.sleep(for: .milliseconds(1300))
                guard !Task.isCancelled else { return }
                self?.dismiss()
            }
        }
    }
}

enum PNG {
    static func encode(_ image: CGImage) throws -> Data {
        guard let data = NSBitmapImageRep(cgImage: image).representation(using: .png, properties: [:])
        else { throw ShotError.export }
        return data
    }

    static func load(_ file: URL) throws -> CGImage {
        guard let source = CGImageSourceCreateWithURL(file as CFURL, nil),
              let props = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [String: Any],
              let w = props[kCGImagePropertyPixelWidth as String] as? Int,
              let h = props[kCGImagePropertyPixelHeight as String] as? Int,
              w > 0, h > 0, w <= 100_000_000 / h else { throw ShotError.badFile }
        let options: [CFString: Any] = [
            kCGImageSourceCreateThumbnailWithTransform: true,
            kCGImageSourceCreateThumbnailFromImageAlways: true,
            kCGImageSourceThumbnailMaxPixelSize: max(w, h)
        ]
        guard let image = CGImageSourceCreateThumbnailAtIndex(source, 0, options as CFDictionary)
        else { throw ShotError.badFile }
        return image
    }
}
