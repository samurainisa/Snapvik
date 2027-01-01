import AppKit
import SwiftUI

@MainActor
final class Welcome: NSObject, NSWindowDelegate {
    static let shared = Welcome()
    private var window: NSWindow?

    func show(_ open: @escaping () -> Void) {
        dismiss()
        let panel = NSWindow(contentRect: .zero, styleMask: [.titled, .closable, .fullSizeContentView],
                             backing: .buffered, defer: false)
        panel.title = "Snapvik"
        panel.titleVisibility = .hidden
        panel.titlebarAppearsTransparent = true
        panel.appearance = NSAppearance(named: .darkAqua)
        panel.backgroundColor = NSColor(srgbRed: 0.095, green: 0.101, blue: 0.119, alpha: 1)
        panel.isReleasedWhenClosed = false
        panel.isMovableByWindowBackground = true
        panel.delegate = self
        let view = FirstLook(shortcut: Bindings.shared.label("area")) { [weak self] in
            self?.dismiss()
            open()
        }
        let controller = NSHostingController(rootView: view)
        panel.contentViewController = controller
        panel.setContentSize(controller.view.fittingSize)
        panel.center()
        self.window = panel
        NSApp.activate(ignoringOtherApps: true)
        panel.makeKeyAndOrderFront(nil)
    }

    func dismiss() {
        window?.orderOut(nil)
        window = nil
    }

    func windowWillClose(_ notification: Notification) { window = nil }
}

struct FirstLook: View {
    let shortcut: String
    let open: () -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            if let url = Bundle.main.url(forResource: "Welcome", withExtension: "png"),
               let image = NSImage(contentsOf: url) {
                Image(nsImage: image).resizable().aspectRatio(contentMode: .fill)
                    .frame(width: 472, height: 236).clipped().accessibilityHidden(true)
            }
            VStack(alignment: .leading, spacing: 11) {
                HStack(spacing: 10) {
                    Image(nsImage: NSApp.applicationIconImage).resizable()
                        .frame(width: 38, height: 38).accessibilityHidden(true)
                    Text("Snapvik").font(.system(size: 26, weight: .bold, design: .rounded))
                }
                Text(shortcut.isEmpty ? "Выберите область в меню Snapvik и нажмите Enter, чтобы скопировать снимок." :
                    "Нажмите \(shortcut), выделите область и нажмите Enter, чтобы скопировать снимок.")
                    .font(.system(size: 15)).foregroundStyle(.secondary)
                    .lineSpacing(3).fixedSize(horizontal: false, vertical: true)
                HStack(spacing: 8) {
                    Image(systemName: "viewfinder").font(.system(size: 16)).accessibilityHidden(true)
                    Text("Ищите значок в строке меню").font(.callout)
                    Spacer()
                    Button("Открыть меню", action: open)
                        .controlSize(.large).buttonStyle(.borderedProminent)
                        .tint(Color(red: 0.04, green: 0.48, blue: 0.39))
                        .keyboardShortcut(.defaultAction)
                }.padding(.top, 5)
            }.padding(.horizontal, 24).padding(.top, 17).padding(.bottom, 23)
        }
        .frame(width: 472)
        .fixedSize(horizontal: false, vertical: true)
        .ignoresSafeArea()
    }
}
