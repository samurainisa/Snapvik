import AppKit
import SwiftUI
import ServiceManagement

enum MenuAction {
    case capture(CaptureKind), openImage, permission, closePins, bindings, updates, quit
}

@MainActor @Observable
final class MenuState {
    let updates = UpdateCenter()
    var settings = false
    var access = false
    var requested = UserDefaults.standard.bool(forKey: "access.prompt.snapvik")
    var login = false
    var approval = false
    var pinCount = 0
    var message: String?
    var quick = UserDefaults.standard.bool(forKey: "quick") {
        didSet { UserDefaults.standard.set(quick, forKey: "quick") }
    }
    var delay = 0
    var perform: ((MenuAction) -> Void)?

    func refresh() {
        access = CGPreflightScreenCaptureAccess()
        let status = SMAppService.mainApp.status
        login = status == .enabled
        approval = status == .requiresApproval
    }

    func setLogin(_ enabled: Bool) {
        do {
            if enabled { try SMAppService.mainApp.register() }
            else { try SMAppService.mainApp.unregister() }
            message = nil
        } catch {
            message = "Проверьте объекты входа в настройках macOS."
            NSLog("Login item: %@", error.localizedDescription)
        }
        refresh()
    }
}

private struct TileStyle: ButtonStyle {
    var primary = false
    @Environment(\.colorScheme) private var scheme
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    func makeBody(configuration: Configuration) -> some View {
        Tile(label: configuration.label, pressed: configuration.isPressed, main: primary,
             dark: scheme == .dark, animate: !reduceMotion)
    }

    private struct Tile: View {
        let label: ButtonStyle.Configuration.Label
        let pressed: Bool
        let main: Bool
        let dark: Bool
        let animate: Bool
        @State private var hovered = false

        var body: some View {
            label
                .foregroundStyle(main ? Color(red: 0.02, green: 0.17, blue: 0.16) : .primary)
                .background {
                    let shape = RoundedRectangle(cornerRadius: 13, style: .continuous)
                    if main {
                        shape.fill(LinearGradient(colors: [Color(red: 0.53, green: 0.98, blue: 0.84),
                                                            Color(red: 0.30, green: 0.90, blue: 0.79)],
                                                  startPoint: .topLeading, endPoint: .bottomTrailing))
                            .overlay(shape.fill(.white.opacity(hovered ? 0.14 : 0)))
                    } else {
                        shape.fill(Color.primary.opacity(hovered ? 0.12 : (dark ? 0.075 : 0.055)))
                    }
                    shape.strokeBorder(Color.primary.opacity(0.055))
                }
                .contentShape(.rect(cornerRadius: 13))
                .opacity(pressed ? 0.76 : 1)
                .onHover { hovered = $0 }
                .animation(animate ? .easeOut(duration: 0.12) : nil, value: hovered)
        }
    }
}

struct SnapvikMenu: View {
    @Bindable var state: MenuState
    private let bindings = Bindings.shared
    @Environment(\.colorScheme) private var scheme
    private var accent: Color { scheme == .dark ? Color(red: 0.39, green: 0.95, blue: 0.80) :
        Color(red: 0, green: 0.40, blue: 0.34) }

    var body: some View {
        VStack(spacing: 14) {
            header
            if state.settings { preferences } else { actions }
            if let message = state.message {
                Text(message).font(.callout).foregroundStyle(.secondary)
                    .frame(maxWidth: .infinity, alignment: .leading).fixedSize(horizontal: false, vertical: true)
            }
            if !state.access {
                Divider()
                HStack(spacing: 10) {
                    Image(systemName: "lock.shield").font(.title2).foregroundStyle(accent).accessibilityHidden(true)
                    VStack(alignment: .leading, spacing: 3) {
                        Text("Доступ к экрану").fontWeight(.medium)
                        Text(state.requested ? "Включите Snapvik в macOS" : "Нужен для снимков").font(.caption).foregroundStyle(.secondary)
                    }
                    Spacer()
                    Button(state.requested ? "Настройки" : "Разрешить") { state.perform?(.permission) }
                        .controlSize(.regular)
                }
            }
        }
        .font(.system(size: 13))
        .padding(16)
        .frame(width: 336)
        .fixedSize(horizontal: false, vertical: true)
        .tint(accent)
    }

    private var header: some View {
        HStack(spacing: 9) {
            if state.settings {
                Button { state.settings = false; state.message = nil } label: {
                    Image(systemName: "chevron.left").font(.system(size: 14, weight: .semibold)).frame(width: 26, height: 28)
                }.buttonStyle(.plain).accessibilityLabel("Назад").help("Назад")
                Text("Настройки").font(.system(size: 16, weight: .semibold))
            } else {
                Image(nsImage: NSApplication.shared.applicationIconImage)
                    .resizable().frame(width: 32, height: 32).accessibilityHidden(true)
                Text("Snapvik").font(.system(size: 19, weight: .bold, design: .rounded))
            }
            Spacer()
            if !state.settings {
                Menu {
                    ForEach([0, 3, 5, 10], id: \.self) { seconds in
                        Button {
                            state.delay = seconds
                        } label: {
                            let name = seconds == 0 ? "Без таймера" : "Через \(seconds) с"
                            if state.delay == seconds { Label(name, systemImage: "checkmark") }
                            else { Text(name) }
                        }
                    }
                } label: {
                    HStack(spacing: 3) {
                        Image(systemName: "timer").font(.system(size: 15))
                        if state.delay > 0 { Text("\(state.delay) с").monospacedDigit() }
                    }
                    .frame(minWidth: 26, minHeight: 28)
                    .foregroundStyle(state.delay > 0 ? accent : .secondary)
                }.menuStyle(.borderlessButton).menuIndicator(.hidden).fixedSize()
                    .accessibilityLabel("Таймер снимка").help(bindings.help("timer"))
                Button { state.settings = true; state.message = nil } label: {
                    Image(systemName: "gearshape").font(.system(size: 16)).frame(width: 28, height: 28)
                        .overlay(alignment: .topTrailing) {
                            if state.updates.release != nil {
                                Circle().fill(accent).frame(width: 7, height: 7)
                            }
                        }
                }.buttonStyle(.plain).foregroundStyle(.secondary)
                    .accessibilityLabel(state.updates.release == nil ? "Настройки" : "Настройки. Доступно обновление")
                    .help(bindings.help("settings")).keyboardShortcut(",", modifiers: .command)
            } else {
                Text("v\(Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "1.0")")
                    .font(.caption).foregroundStyle(.secondary)
            }
        }.frame(height: 32)
    }

    private var actions: some View {
        VStack(spacing: 8) {
            Button { state.perform?(.capture(.area)) } label: {
                HStack(spacing: 10) {
                    Image(systemName: "viewfinder").font(.system(size: 20, weight: .medium))
                    Text("Выбрать область").font(.system(size: 14, weight: .semibold))
                        .lineLimit(1).minimumScaleFactor(0.82)
                    Spacer(minLength: 0)
                    let keys = bindings.keys("area")
                    if keys.count > 3 || keys.contains(where: { $0.count > 3 }) {
                        Text(keys.joined()).font(.system(size: 12, weight: .semibold))
                            .lineLimit(1).minimumScaleFactor(0.82)
                            .padding(.horizontal, 7).frame(height: 22)
                            .background(.black.opacity(0.08), in: .rect(cornerRadius: 5))
                            .layoutPriority(1)
                    } else if !keys.isEmpty {
                        HStack(spacing: 3) {
                            ForEach(keys, id: \.self) { key in
                                Text(key).font(.system(size: 12, weight: .semibold))
                                    .padding(.horizontal, 4)
                                    .frame(minWidth: 21, minHeight: 22)
                                    .background(.black.opacity(0.08), in: .rect(cornerRadius: 5))
                            }
                        }.lineLimit(1).minimumScaleFactor(0.7)
                    }
                }.padding(.horizontal, 14).frame(height: 52)
            }.buttonStyle(TileStyle(primary: true))
            HStack(spacing: 8) {
                captureButton("Окно", symbol: "macwindow", kind: .window)
                captureButton("Весь экран", symbol: "display", kind: .display)
            }
            HStack {
                Button { state.perform?(.openImage) } label: {
                    Label("Открыть файл", systemImage: "photo").padding(.vertical, 6)
                }.buttonStyle(.plain).foregroundStyle(.secondary).keyboardShortcut("o").help(bindings.help("open"))
                Spacer()
                Toggle("Сразу в буфер", isOn: $state.quick)
                    .toggleStyle(.switch).controlSize(.small)
                    .help(bindings.help("quick"))
            }.padding(.horizontal, 3).padding(.top, 4)
            if state.pinCount > 0 {
                Button("Закрыть закреплённые снимки (\(state.pinCount))") { state.perform?(.closePins) }
                    .buttonStyle(.link)
            }
        }
    }

    private func captureButton(_ title: String, symbol: String, kind: CaptureKind) -> some View {
        Button { state.perform?(.capture(kind)) } label: {
            HStack(spacing: 7) {
                Image(systemName: symbol).font(.system(size: 15))
                Text(title).fontWeight(.medium)
            }.frame(maxWidth: .infinity, minHeight: 44)
        }.buttonStyle(TileStyle()).help(bindings.help(kind == .window ? "window" : "display"))
    }

    private var preferences: some View {
        VStack(spacing: 13) {
            Button { state.perform?(.bindings) } label: {
                HStack(spacing: 8) {
                    Image(systemName: "keyboard").font(.system(size: 16)).foregroundStyle(accent)
                    Text("Клавиши, мышь и панель").fontWeight(.medium)
                    Spacer()
                    Image(systemName: "chevron.right").foregroundStyle(.secondary)
                }.padding(.horizontal, 12).frame(height: 40)
            }
            .buttonStyle(TileStyle())
            .help(bindings.help("bindings"))
            Button { state.perform?(.updates) } label: {
                HStack(spacing: 8) {
                    Image(systemName: "arrow.down.circle").font(.system(size: 16)).foregroundStyle(accent)
                    Text("Обновления и отзыв").fontWeight(.medium)
                    Spacer(minLength: 0)
                    if let release = state.updates.release {
                        Text("v\(release.version.description)").font(.caption.bold()).foregroundStyle(accent)
                            .lineLimit(1).minimumScaleFactor(0.7)
                    }
                    Image(systemName: "chevron.right").foregroundStyle(.secondary)
                }.padding(.horizontal, 12).frame(height: 40)
            }
            .buttonStyle(TileStyle())
            .help(bindings.help("updates"))
            HStack {
                Text("Запускать при входе")
                Spacer()
                Toggle("Запускать при входе", isOn: Binding(get: { state.login }, set: { state.setLogin($0) }))
                    .labelsHidden().toggleStyle(.switch).controlSize(.small)
            }
            if state.approval {
                Button("Подтвердить в объектах входа") { SMAppService.openSystemSettingsLoginItems() }
            }
            Divider()
            VStack(spacing: 7) {
                hint("Снимок области", ["area"])
                hint("Копировать", ["confirm", "copy"])
                hint("Сохранить PNG", ["save"])
                hint("Закрепить поверх окон", ["pin"])
                hint("Скрыть панель", ["toolbar"])
                hint("Закрыть редактор", ["cancel", "close"])
            }.font(.callout).foregroundStyle(.secondary)
            Divider()
            HStack {
                Link("GitHub", destination: URL(string: "https://github.com/samurainisa/Snapvik")!)
                Spacer()
                Button("Завершить Snapvik") { state.perform?(.quit) }.keyboardShortcut("q")
            }
        }
    }

    private func hint(_ title: String, _ commands: [String]) -> some View {
        let keys = commands.map { bindings.label($0) }.filter { !$0.isEmpty }
        return HStack {
            Text(title)
            Spacer()
            Text(keys.isEmpty ? "—" : keys.joined(separator: "  или  "))
                .fontWeight(.medium).lineLimit(1).minimumScaleFactor(0.75)
        }
    }
}
