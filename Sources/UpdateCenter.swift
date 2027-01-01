import AppKit
import SwiftUI
import UniformTypeIdentifiers

@MainActor @Observable
final class UpdateCenter {
    enum Phase { case idle, checking, choosing, downloading }

    private enum Store {
        static let automatic = "updates.daily"
        static let attempted = "updates.attempted"
        static let checked = "updates.checked"
        static let envelope = "updates.signed"
    }

    private let defaults: UserDefaults
    private let keyURL: URL?
    private let loadManifest: () async throws -> Data
    let installed: ReleaseVersion?
    private(set) var automatic: Bool
    private(set) var release: SignedRelease?
    private(set) var checked: Date?
    private(set) var phase = Phase.idle
    private(set) var progress = 0.0
    private(set) var error: String?
    private(set) var saved: URL?
    @ObservationIgnored private var window: NSWindow?
    @ObservationIgnored private var scheduled: Task<Void, Never>?
    @ObservationIgnored private var transfer: Task<Void, Never>?
    @ObservationIgnored private var backgroundCheck = false

    init(defaults: UserDefaults = .standard,
         version: String? = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String,
         keyURL: URL? = Bundle.main.url(forResource: "UpdatePublicKey", withExtension: "txt"),
         loadManifest: @escaping () async throws -> Data = UpdateTransfer.manifest) {
        self.defaults = defaults
        self.keyURL = keyURL
        self.loadManifest = loadManifest
        installed = version.flatMap(ReleaseVersion.init)
        automatic = defaults.bool(forKey: Store.automatic)
        if let installed, let data = defaults.data(forKey: Store.envelope),
           let key = try? SignedRelease.publicKey(at: keyURL) {
            do {
                release = try SignedRelease.verify(data, key: key, installed: installed)
                checked = defaults.object(forKey: Store.checked) as? Date
            } catch {
                // A corrupted local cache is never a source of download instructions.
                defaults.removeObject(forKey: Store.envelope)
            }
        }
    }

    static func waitUntilNextCheck(lastAttempt: Date?, now: Date) -> TimeInterval {
        guard let lastAttempt, lastAttempt <= now else { return 0 }
        return max(0, 86_400 - now.timeIntervalSince(lastAttempt))
    }

    func setAutomatic(_ enabled: Bool) {
        automatic = enabled
        defaults.set(enabled, forKey: Store.automatic)
        if !enabled && backgroundCheck { transfer?.cancel() }
        schedule()
    }

    func schedule() {
        scheduled?.cancel()
        guard automatic, installed != nil, phase == .idle else { return }
        let wait = Self.waitUntilNextCheck(lastAttempt: defaults.object(forKey: Store.attempted) as? Date, now: Date())
        scheduled = Task { [weak self] in
            if wait > 0 { try? await Task.sleep(for: .seconds(wait)) }
            guard !Task.isCancelled, let self, self.automatic else { return }
            self.check(inBackground: true)
        }
    }

    func check(inBackground: Bool = false) {
        guard phase == .idle else { return }
        guard let installed else { error = "Не удалось определить установленную версию."; return }
        defaults.set(Date(), forKey: Store.attempted)
        scheduled?.cancel()
        phase = .checking
        backgroundCheck = inBackground
        error = nil
        transfer = Task {
            defer { finish() }
            do {
                try Task.checkCancellation()
                let key = try SignedRelease.publicKey(at: keyURL)
                let data = try await loadManifest()
                try Task.checkCancellation()
                let verified = try SignedRelease.verify(data, key: key, installed: installed)
                if release?.version != verified?.version || release?.archive.sha256 != verified?.archive.sha256 { saved = nil }
                release = verified
                checked = Date()
                defaults.set(data, forKey: Store.envelope)
                defaults.set(checked, forKey: Store.checked)
            } catch {
                if !Task.isCancelled { report(error) }
            }
        }
    }

    func chooseDestination() {
        guard let release, let window, phase == .idle else { return }
        phase = .choosing
        let panel = NSSavePanel()
        panel.nameFieldStringValue = release.archive.name
        panel.allowedContentTypes = [.zip]
        panel.canCreateDirectories = true
        panel.prompt = "Скачать"
        panel.message = "Snapvik проверит размер и SHA-256 архива перед сохранением."
        panel.beginSheetModal(for: window) { [weak self] result in
            guard let self else { return }
            guard result == .OK, let url = panel.url else { self.finish(); return }
            self.download(release, to: url)
        }
    }

    private func download(_ release: SignedRelease, to url: URL) {
        phase = .downloading
        progress = 0
        error = nil
        saved = nil
        transfer = Task {
            defer { finish() }
            do {
                try await UpdateTransfer.download(release, to: url) { fraction in
                    await self.setProgress(fraction)
                }
                saved = url
                if window?.isVisible == true, NSApp.isActive { reveal() }
            } catch {
                if !Task.isCancelled { report(error) }
            }
        }
    }

    private func setProgress(_ fraction: Double) { progress = fraction }

    func cancel() { transfer?.cancel() }

    func reveal() {
        guard let saved else { return }
        NSWorkspace.shared.activateFileViewerSelecting([saved])
    }

    private func report(_ problem: Error) {
        let failure = (problem as? UpdateError) ?? .unavailable
        if phase == .checking && failure != .unavailable {
            release = nil
            checked = nil
            defaults.removeObject(forKey: Store.envelope)
        }
        error = failure.localizedDescription
    }

    private func finish() {
        transfer = nil
        phase = .idle
        backgroundCheck = false
        schedule()
    }

    func show() {
        let panel = makeWindow()
        NSApp.activate(ignoringOtherApps: true)
        if panel.isMiniaturized { panel.deminiaturize(nil) }
        panel.makeKeyAndOrderFront(nil)
    }

    func makeWindow() -> NSWindow {
        if let window { return window }
        let frame = NSRect(x: 0, y: 0, width: 516, height: 408)
        let panel = NSWindow(contentRect: frame, styleMask: [.titled, .closable, .miniaturizable],
                             backing: .buffered, defer: false)
        panel.title = "Обновления и отзыв"
        panel.isReleasedWhenClosed = false
        window = panel
        let host = NSHostingController(rootView: ScrollView {
            UpdatesView(center: self)
                .onGeometryChange(for: CGFloat.self) { $0.size.height } action: { [weak self] height in
                    self?.fit(height: height)
                }
        }.onExitCommand { [weak self] in self?.window?.performClose(nil) })
        host.sizingOptions = []
        panel.contentViewController = host
        panel.setContentSize(frame.size)
        panel.center()
        return panel
    }

    private func fit(height: CGFloat) {
        guard let window, let screen = window.screen ?? NSScreen.main else { return }
        let size = NSSize(width: 516, height: min(ceil(height), screen.visibleFrame.height - 70))
        var frame = window.frameRect(forContentRect: NSRect(origin: .zero, size: size))
        frame.origin = NSPoint(x: window.frame.minX, y: max(screen.visibleFrame.minY, window.frame.maxY - frame.height))
        if frame != window.frame { window.setFrame(frame, display: true) }
    }

    func hide() {
        if phase != .choosing { window?.orderOut(nil) }
    }
}

struct UpdatesView: View {
    let center: UpdateCenter
    @Environment(\.colorScheme) private var scheme
    private var accent: Color {
        scheme == .dark ? Color(red: 0.39, green: 0.95, blue: 0.80) : Color(red: 0, green: 0.40, blue: 0.34)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            HStack(spacing: 12) {
                Image(nsImage: NSApp.applicationIconImage).resizable().frame(width: 60, height: 60).accessibilityHidden(true)
                VStack(alignment: .leading, spacing: 3) {
                    Text("Snapvik").font(.system(size: 24, weight: .bold, design: .rounded))
                    Text("Версия \(center.installed?.description ?? "—")  ·  macOS").foregroundStyle(.secondary)
                }
                Spacer()
                if center.phase == .checking {
                    ProgressView().controlSize(.small)
                    Button("Отменить") { center.cancel() }
                } else {
                    Button { center.check() } label: { Label("Проверить", systemImage: "arrow.clockwise") }
                        .buttonStyle(.borderedProminent).controlSize(.large)
                        .tint(Color(red: 0.04, green: 0.46, blue: 0.37))
                        .disabled(center.phase != .idle)
                        .accessibilityLabel("Проверить обновления")
                }
            }
            VStack(alignment: .leading, spacing: 9) {
                HStack {
                    Text("Обновления").font(.headline)
                    Spacer()
                    external("Открыть релиз", url: center.release?.releaseURL ?? UpdateLinks.latest)
                }
                card {
                    status
                    Divider()
                    HStack(spacing: 12) {
                        symbol("clock.arrow.circlepath")
                        VStack(alignment: .leading, spacing: 3) {
                            Text("Проверять раз в сутки").fontWeight(.medium)
                            Text("Запрос к GitHub. Загрузка только по вашей команде.")
                                .font(.callout).foregroundStyle(.secondary)
                        }
                        Spacer(minLength: 0)
                        Toggle("Проверять раз в сутки", isOn: Binding(get: { center.automatic }, set: center.setAutomatic))
                            .labelsHidden().toggleStyle(.switch).controlSize(.small)
                    }
                }
            }
            if center.saved != nil { installation }
            VStack(alignment: .leading, spacing: 9) {
                Text("Обратная связь").font(.headline)
                if let installed = center.installed {
                    card {
                        feedback("Сообщить об ошибке", icon: "ladybug", url: UpdateLinks.feedback(bug: true, installed: installed))
                        Divider()
                        feedback("Предложить идею", icon: "lightbulb", url: UpdateLinks.feedback(bug: false, installed: installed))
                    }
                }
                Text("Нужен аккаунт GitHub. Сообщения публичны. В форме заранее указаны только версия и платформа. Вы сами решаете, что опубликовать.")
                    .font(.callout).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            }
        }
        .padding(22)
        .frame(width: 516)
        .fixedSize(horizontal: false, vertical: true)
        .tint(accent)
    }

    private func card<Content: View>(@ViewBuilder _ content: () -> Content) -> some View {
        VStack(alignment: .leading, spacing: 12, content: content)
            .frame(maxWidth: .infinity, alignment: .leading).padding(14)
            .background(Color(nsColor: .controlBackgroundColor).opacity(0.65), in: .rect(cornerRadius: 13))
            .overlay(RoundedRectangle(cornerRadius: 13).stroke(.primary.opacity(0.09)))
    }

    private func symbol(_ name: String) -> some View {
        Image(systemName: name).font(.system(size: 17)).foregroundStyle(accent).frame(width: 22).accessibilityHidden(true)
    }

    private func external(_ title: String, url: URL) -> some View {
        Link(destination: url) {
            HStack(spacing: 4) {
                Text(title)
                Image(systemName: "arrow.up.right").font(.caption).accessibilityHidden(true)
            }
        }.font(.callout)
    }

    private func feedback(_ title: String, icon: String, url: URL) -> some View {
        Link(destination: url) {
            HStack(spacing: 12) {
                symbol(icon)
                Text(title).foregroundStyle(.primary)
                Spacer()
                Image(systemName: "arrow.up.right").font(.callout).foregroundStyle(.secondary).accessibilityHidden(true)
            }.frame(minHeight: 21).contentShape(Rectangle())
        }.buttonStyle(.plain)
    }

    @ViewBuilder private var status: some View {
        HStack(spacing: 12) {
            symbol(center.release != nil ? "arrow.down.circle" : center.checked != nil ? "checkmark.circle" : "shippingbox")
            VStack(alignment: .leading, spacing: 3) {
                Text(statusTitle).fontWeight(.semibold)
                if let checked = center.checked {
                    Text("Последняя проверка \(checked.formatted(date: .abbreviated, time: .shortened))")
                        .foregroundStyle(.secondary).font(.callout)
                }
            }
            Spacer(minLength: 0)
            if let release = center.release {
                if center.phase == .downloading {
                    Button("Отменить") { center.cancel() }
                } else {
                    Button(center.saved == nil ? "Скачать" : "Скачать ещё раз") { center.chooseDestination() }
                        .disabled(center.phase != .idle)
                        .help(release.archive.name)
                }
            }
        }
        if let problem = center.error {
            Label(problem, systemImage: "exclamationmark.triangle")
                .font(.callout).fixedSize(horizontal: false, vertical: true).accessibilityLabel(problem)
        }
        if let release = center.release {
            if center.phase == .downloading {
                ProgressView(value: center.progress).accessibilityLabel("Загрузка архива")
            } else if center.saved == nil && !release.notes.isEmpty {
                Text(verbatim: release.notes).font(.callout).lineLimit(4).textSelection(.enabled)
                    .fixedSize(horizontal: false, vertical: true)
            }
            Text("ZIP  ·  \(ByteCountFormatter.string(fromByteCount: Int64(release.archive.size), countStyle: .file))  ·  Apple Silicon")
                .foregroundStyle(.secondary).font(.caption)
        }
    }

    private var statusTitle: String {
        if center.phase == .checking { return "Проверяем обновления…" }
        if center.phase == .downloading { return "Загрузка \(Int(center.progress * 100)) %" }
        if let release = center.release { return "Доступна версия \(release.version)" }
        if center.error != nil { return "Проверка не завершена" }
        return center.checked == nil ? "Проверка ещё не проводилась" : "Установлена последняя версия"
    }

    private var installation: some View {
        VStack(alignment: .leading, spacing: 7) {
            HStack {
                Label("Архив проверен", systemImage: "checkmark.shield").font(.headline).foregroundStyle(accent)
                Spacer()
                Button("Показать в Finder") { center.reveal() }
            }
            Text("Завершите Snapvik через настройки в меню. Распакуйте ZIP и перенесите Snapvik.app в «Программы» с заменой старой версии. Запустите Snapvik.")
            Text("Из-за локальной подписи ad hoc может потребоваться заново добавить Snapvik в «Системные настройки» → «Конфиденциальность и безопасность» → «Запись экрана и системного звука».")
                .foregroundStyle(.secondary)
        }.font(.callout).fixedSize(horizontal: false, vertical: true)
    }
}
