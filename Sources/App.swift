import AppKit
import ServiceManagement
import SwiftUI
import ScreenCaptureKit
import UniformTypeIdentifiers

@main @MainActor
final class Sadov: NSObject, NSApplicationDelegate {
    private let state = MenuState()
    private let hotkey = GlobalShortcut()
    private let pins = Pins()
    private let hud = Feedback()
    private var status: NSStatusItem!
    private let popover = NSPopover()
    private var detached: NSPanel?
    private var windows: [OverlayWindow] = []
    private var pending: Task<Void, Never>?
    private var modal = false
    private var previousApp: NSRunningApplication?
    private var dismissMonitor: Any?

    static func main() {
        let app = NSApplication.shared
        let delegate = Sadov()
        app.setActivationPolicy(.accessory)
        app.delegate = delegate
        withExtendedLifetime(delegate) { app.run() }
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        setUpEditMenu()
        status = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        if let button = status.button {
            button.image = NSImage(systemSymbolName: "viewfinder", accessibilityDescription: "Sadov")
            button.target = self
            button.action = #selector(menuClick)
            button.sendAction(on: [.leftMouseUp, .rightMouseUp])
        }
        popover.behavior = .transient
        popover.animates = false
        popover.contentViewController = NSHostingController(rootView: SadovMenu(state: state))
        state.perform = { [weak self] in self?.menuAction($0) }
        state.changeShortcut = { [weak self] in self?.changeShortcut($0) }
        pins.onChange = { [weak self] count in self?.state.pinCount = count }
        pins.onCopy = { [weak self] image in self?.copy(image) }
        pins.onSave = { [weak self] image in _ = self?.save(image) }
        hotkey.pressed = { [weak self] in self?.begin(.area) }
        let key = Shortcut(rawValue: UserDefaults.standard.integer(forKey: "shortcut")) ?? .commandTwo
        for candidate in [key] + Shortcut.allCases.filter({ $0 != key }) {
            changeShortcut(candidate)
            if state.shortcutActive { break }
        }
        state.refresh()
        // The installer can opt the user in once. Subsequent launches respect macOS settings.
        if CommandLine.arguments.contains("--enable-login") && !state.login && !state.approval {
            state.setLogin(true)
        }
        let first = !UserDefaults.standard.bool(forKey: "didLaunch")
        UserDefaults.standard.set(true, forKey: "didLaunch")
        NSWorkspace.shared.notificationCenter.addObserver(self, selector: #selector(clearSession),
            name: NSWorkspace.screensDidSleepNotification, object: nil)
        NSWorkspace.shared.notificationCenter.addObserver(self, selector: #selector(clearSession),
            name: NSWorkspace.sessionDidResignActiveNotification, object: nil)
        if CommandLine.arguments.contains("--status") {
            print("login=\(state.login) approval=\(state.approval) screen=\(state.access) hotkey=\(state.shortcutActive) keys=\(state.shortcut.keys.joined())")
            fflush(stdout)
        }
        if CommandLine.arguments.contains("--request-access") && !state.access {
            DispatchQueue.main.async { [weak self] in self?.askPermission() }
        } else if first || CommandLine.arguments.contains("--show") {
            DispatchQueue.main.async { [weak self] in self?.showMenu() }
        }
    }

    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        if windows.isEmpty && !modal { showMenu() }
        return true
    }

    func applicationDidBecomeActive(_ notification: Notification) {
        state.refresh()
        if CommandLine.arguments.contains("--status") {
            print("screen=\(state.access)")
            fflush(stdout)
        }
    }

    func applicationDidChangeScreenParameters(_ notification: Notification) {
        if !windows.isEmpty || pending != nil { clearSession() }
    }

    func applicationDidResignActive(_ notification: Notification) {
        if !modal && !windows.isEmpty { clearSession() }
    }

    func applicationWillTerminate(_ notification: Notification) {
        clearSession()
        pins.closeAll()
        NSWorkspace.shared.notificationCenter.removeObserver(self)
    }

    private func setUpEditMenu() {
        let menu = NSMenu()
        let item = menu.addItem(withTitle: "Правка", action: nil, keyEquivalent: "")
        let edit = NSMenu(title: "Правка")
        item.submenu = edit
        for (name, action, key) in [("Отменить", "undo:", "z"), ("Вырезать", "cut:", "x"),
                                    ("Копировать", "copy:", "c"), ("Вставить", "paste:", "v"),
                                    ("Выбрать всё", "selectAll:", "a")] {
            edit.addItem(withTitle: name, action: NSSelectorFromString(action), keyEquivalent: key)
        }
        NSApp.mainMenu = menu
    }

    private func changeShortcut(_ key: Shortcut) {
        if state.shortcutActive && state.shortcut == key { return }
        if hotkey.register(key) {
            state.shortcut = key
            state.shortcutActive = true
            state.message = nil
            UserDefaults.standard.set(key.rawValue, forKey: "shortcut")
            status.button?.toolTip = "Sadov   \(key.keys.joined())"
        } else {
            state.message = "Сочетание занято. Выберите другое в настройках."
        }
    }

    @objc private func menuClick() {
        if pending != nil { clearSession(); return }
        if NSApp.currentEvent?.type == .rightMouseUp { begin(.area); return }
        if popover.isShown || detached?.isVisible == true { hideMenu() }
        else { showMenu() }
    }

    private func rememberApp() {
        if let front = NSWorkspace.shared.frontmostApplication, front.processIdentifier != getpid() { previousApp = front }
    }

    private func showMenu() {
        guard !modal, windows.isEmpty else { return }
        rememberApp()
        state.refresh()
        state.settings = false
        NSApp.activate(ignoringOtherApps: true)
        if let button = status.button, let frame = button.window?.frame,
           NSScreen.screens.contains(where: { $0.frame.intersects(frame) }) {
            popover.show(relativeTo: button.bounds, of: button, preferredEdge: .minY)
            popover.contentViewController?.view.window?.makeKey()
        } else {
            // The menu bar may be full or hidden by a notch.
            let panel = NSPanel(contentRect: .zero, styleMask: [.titled, .closable, .fullSizeContentView],
                                backing: .buffered, defer: false)
            panel.isReleasedWhenClosed = false
            panel.titlebarAppearsTransparent = true
            panel.titleVisibility = .hidden
            panel.contentViewController = NSHostingController(rootView: SadovMenu(state: state).padding(.top, 16))
            panel.center()
            panel.makeKeyAndOrderFront(nil)
            detached = panel
        }
    }

    private func hideMenu() {
        if popover.isShown { popover.performClose(nil) }
        detached?.orderOut(nil)
        detached = nil
    }

    private func menuAction(_ action: MenuAction) {
        switch action {
        case .capture(let kind): begin(kind)
        case .openImage: openImage()
        case .permission: askPermission()
        case .closePins: pins.closeAll()
        case .quit: NSApp.terminate(nil)
        }
    }

    private func askPermission() {
        hideMenu()
        NSApp.activate(ignoringOtherApps: true)
        let defaults = UserDefaults.standard
        if !defaults.bool(forKey: "asked") {
            defaults.set(true, forKey: "asked")
            state.requested = true
            _ = CGRequestScreenCaptureAccess()
        } else if let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_ScreenCapture") {
            NSWorkspace.shared.open(url)
        }
        state.refresh()
        if state.access { hud.show("Доступ к экрану разрешён") }
    }

    private func begin(_ kind: CaptureKind) {
        guard !modal else { return }
        if pending != nil || !windows.isEmpty { clearSession(); return }
        rememberApp()
        hideMenu()
        hud.dismiss()
        state.refresh()
        guard state.access else { askPermission(); return }
        let screen = NSScreen.pointed
        let delay = state.delay
        state.delay = 0
        if delay > 0 {
            dismissMonitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] event in
                if event.keyCode == 53 { self?.clearSession(); return nil }
                return event
            }
        }
        pending = Task { [weak self] in
            guard let self else { return }
            do {
                for n in (0..<delay).reversed() {
                    hud.show("Снимок через \(n+1) с   ·   \(state.shortcut.keys.joined()) отмена", symbol: "timer", screen: screen, timed: false)
                    try await Task.sleep(for: .seconds(1))
                }
                hud.dismiss()
                removeMonitor()
                try await Task.sleep(for: .milliseconds(65))
                let (shots, candidates) = try await Capture.screens(only: kind == .display ? screen : nil, withWindows: kind == .window)
                try Task.checkCancellation()
                pending = nil
                if kind == .display && state.quick, let shot = shots.first {
                    copy(shot.image)
                    restoreFocus()
                    return
                }
                for shot in shots {
                    let canvas = Canvas(image: shot.image, size: shot.screen.frame.size,
                                        full: kind == .display, quick: state.quick)
                    if kind == .window { configurePicker(canvas, on: shot.screen, candidates: candidates) }
                    add(canvas, on: shot.screen)
                }
                present(preferred: screen)
            } catch {
                if !Task.isCancelled { pending = nil; report(error) }
            }
        }
    }

    private func configurePicker(_ canvas: Canvas, on screen: NSScreen, candidates: [SCWindow]) {
        let top = NSScreen.screens.first?.frame.maxY ?? 0
        let options = candidates.map { window in
            let f = window.frame
            let rect = CGRect(x: f.minX - screen.frame.minX, y: top - f.maxY - screen.frame.minY,
                              width: f.width, height: f.height)
            return (window, rect)
        }
        canvas.windowFrame = { p in options.first(where: { $0.1.contains(p) })?.1 }
        canvas.pickWindow = { [weak self] point in
            guard let self, let choice = options.first(where: { $0.1.contains(point) }) else { return }
            self.closeOverlays()
            self.pending = Task {
                do {
                    let image = try await Capture.window(choice.0)
                    try Task.checkCancellation()
                    self.pending = nil
                    if self.state.quick { self.copy(image); self.restoreFocus() }
                    else { self.edit(image, on: screen) }
                } catch {
                    if !Task.isCancelled { self.pending = nil; self.report(error) }
                }
            }
        }
    }

    private func add(_ canvas: Canvas, on screen: NSScreen) {
        canvas.onCancel = { [weak self] in self?.clearSession(); self?.restoreFocus() }
        canvas.onError = { [weak self] error in self?.report(error) }
        canvas.onResult = { [weak self] operation, image in
            guard let self else { return }
            switch operation {
            case .copy:
                guard self.copy(image) else { return }
            case .pin: self.pins.show(image, scale: screen.backingScaleFactor, on: screen)
            case .save:
                for window in self.windows { window.orderOut(nil) }
                guard self.save(image) else { self.present(preferred: screen); return }
            }
            self.closeOverlays()
            self.restoreFocus()
        }
        windows.append(OverlayWindow(screen: screen, canvas: canvas))
    }

    private func present(preferred: NSScreen?) {
        guard let front = windows.first(where: { $0.screen == preferred }) ?? windows.first else { return }
        NSApp.activate(ignoringOtherApps: true)
        for window in windows { window.orderFrontRegardless() }
        front.makeKeyAndOrderFront(nil)
        front.makeFirstResponder(front.contentView)
        NSCursor.crosshair.set()
    }

    private func closeOverlays() {
        for window in windows { window.orderOut(nil) }
        windows.removeAll()
        NSCursor.arrow.set()
    }

    private func restoreFocus() {
        if NSApp.isActive { previousApp?.activate(options: []) }
        previousApp = nil
    }

    private func removeMonitor() {
        if let dismissMonitor { NSEvent.removeMonitor(dismissMonitor); self.dismissMonitor = nil }
    }

    @objc private func clearSession() {
        pending?.cancel()
        pending = nil
        removeMonitor()
        hud.dismiss()
        closeOverlays()
    }

    private func edit(_ image: CGImage, on screen: NSScreen) {
        let frame = screen.frame.size
        let w = CGFloat(image.width), h = CGFloat(image.height)
        let factor = min(1 / screen.backingScaleFactor, (frame.width - 44) / w, (frame.height - 166) / h)
        let size = CGSize(width: w * factor, height: h * factor)
        let canvas = Canvas(image: image, size: frame, imageSize: size, full: true)
        add(canvas, on: screen)
        present(preferred: screen)
    }

    private func openImage() {
        hideMenu()
        guard let screen = NSScreen.pointed else { return }
        modal = true
        defer { modal = false }
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.png, .jpeg, .heic, .tiff, .webP]
        panel.allowsMultipleSelection = false
        panel.canChooseDirectories = false
        panel.prompt = "Открыть"
        guard panel.runModal() == .OK, let url = panel.url else { restoreFocus(); return }
        do { edit(try PNG.load(url), on: screen) }
        catch { report(error) }
    }

    @discardableResult
    private func copy(_ image: CGImage) -> Bool {
        do {
            let data = try PNG.encode(image)
            let board = NSPasteboard.general
            board.clearContents()
            guard board.setData(data, forType: .png) else { throw ShotError.clipboard }
            hud.show("Скопировано   ·   \(image.width) × \(image.height)")
            return true
        } catch { report(error); return false }
    }

    private func save(_ image: CGImage) -> Bool {
        modal = true
        defer { modal = false }
        NSApp.activate(ignoringOtherApps: true)
        let panel = NSSavePanel()
        let date = DateFormatter()
        date.locale = Locale(identifier: "en_US_POSIX")
        date.dateFormat = "yyyy-MM-dd HH.mm.ss"
        panel.nameFieldStringValue = "Sadov \(date.string(from: Date())).png"
        panel.allowedContentTypes = [.png]
        panel.canCreateDirectories = true
        guard panel.runModal() == .OK, let url = panel.url else { return false }
        do {
            try PNG.encode(image).write(to: url, options: .atomic)
            hud.show("Снимок сохранён")
            return true
        } catch { report(error); return false }
    }

    private func report(_ error: Error) {
        if !windows.isEmpty {
            hud.show(error.localizedDescription, symbol: "exclamationmark.triangle")
            return
        }
        let alert = NSAlert()
        alert.messageText = "Sadov"
        alert.informativeText = error.localizedDescription
        alert.addButton(withTitle: "Закрыть")
        alert.alertStyle = .warning
        NSApp.activate(ignoringOtherApps: true)
        alert.runModal()
    }
}
