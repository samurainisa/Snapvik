import AppKit
import ScreenCaptureKit

enum CaptureKind { case area, window, display }

struct Snapshot {
    let image: CGImage
    let screen: NSScreen
}

extension NSScreen {
    static var pointed: NSScreen? {
        screens.first { $0.frame.contains(NSEvent.mouseLocation) } ?? main
    }
    var displayID: CGDirectDisplayID? {
        (deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? NSNumber)?.uint32Value
    }
}

enum ShotError: LocalizedError {
    case noDisplay, noWindows, export, clipboard, badFile
    var errorDescription: String? {
        switch self {
        case .noDisplay: "Экран недоступен. Проверьте подключение монитора."
        case .noWindows: "Нет доступных окон. Откройте окно и повторите снимок."
        case .export: "Не удалось создать изображение. Попробуйте уменьшить область."
        case .clipboard: "Не удалось скопировать снимок в буфер обмена."
        case .badFile: "Не удалось открыть изображение. Выберите другой файл."
        }
    }
}

@MainActor
enum Capture {
    static func screens(only target: NSScreen?, withWindows: Bool) async throws -> ([Snapshot], [SCWindow]) {
        let content = try await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: true)
        let ownWindows = content.windows.filter { $0.owningApplication?.processID == getpid() }
        var shots = [Snapshot]()
        // Keep all overlays hidden until the last display has been captured.
        for screen in NSScreen.screens where target == nil || screen == target {
            guard let display = content.displays.first(where: { $0.displayID == screen.displayID }) else { continue }
            let filter = SCContentFilter(display: display, excludingWindows: ownWindows)
            let config = SCStreamConfiguration()
            config.width = Int(screen.frame.width * screen.backingScaleFactor)
            config.height = Int(screen.frame.height * screen.backingScaleFactor)
            config.showsCursor = false
            let image = try await SCScreenshotManager.captureImage(contentFilter: filter, configuration: config)
            try Task.checkCancellation()
            shots.append(Snapshot(image: image, screen: screen))
        }
        guard !shots.isEmpty else { throw ShotError.noDisplay }
        guard withWindows else { return (shots, []) }
        let candidates = content.windows.filter {
            $0.isOnScreen && $0.windowLayer == 0 && $0.frame.width > 24 && $0.frame.height > 24 &&
            $0.owningApplication != nil && $0.owningApplication?.processID != getpid()
        }
        // CGWindowList supplies the front-to-back order of overlapping windows.
        let visible = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID) as? [[String: Any]]
        let order = visible?.compactMap { ($0[kCGWindowNumber as String] as? NSNumber)?.uint32Value } ?? []
        let sorted = candidates.sorted {
            (order.firstIndex(of: $0.windowID) ?? Int.max) < (order.firstIndex(of: $1.windowID) ?? Int.max)
        }
        guard !sorted.isEmpty else { throw ShotError.noWindows }
        return (shots, sorted)
    }

    static func window(_ window: SCWindow) async throws -> CGImage {
        let filter = SCContentFilter(desktopIndependentWindow: window)
        let config = SCStreamConfiguration()
        let scale = CGFloat(filter.pointPixelScale)
        config.width = max(1, Int((filter.contentRect.width * scale).rounded()))
        config.height = max(1, Int((filter.contentRect.height * scale).rounded()))
        config.showsCursor = false
        config.ignoreShadowsSingleWindow = true
        config.shouldBeOpaque = false
        return try await SCScreenshotManager.captureImage(contentFilter: filter, configuration: config)
    }
}
