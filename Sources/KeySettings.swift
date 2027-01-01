import AppKit
import SwiftUI

/// Capture only key events addressed to this window while the recorder is armed.
/// This also receives chords consumed by the macOS Edit menu before keyDown.
final class KeySettingsWindow: NSWindow {
    private weak var bindings: Bindings?

    init(bindings: Bindings) {
        self.bindings = bindings
        super.init(contentRect: NSRect(x: 0, y: 0, width: 610, height: 610),
                   styleMask: [.titled, .closable, .miniaturizable, .resizable],
                   backing: .buffered, defer: false)
        title = "Управление"
        isReleasedWhenClosed = false
        let host = NSHostingController(rootView: KeySettings(bindings: bindings))
        host.sizingOptions = []
        contentViewController = host
        contentMinSize = NSSize(width: 570, height: 425)
        setContentSize(NSSize(width: 610, height: min(610, (NSScreen.main?.visibleFrame.height ?? 640) - 70)))
        center()
    }

    override func sendEvent(_ event: NSEvent) {
        if event.type == .keyDown, let bindings, bindings.recording != nil {
            if !event.isARepeat { bindings.record(KeyChord(event)) }
            return
        }
        super.sendEvent(event)
    }

    override func resignKey() {
        if bindings?.recording != nil { bindings?.listen(nil) }
        super.resignKey()
    }
}

private enum ControlPage: String, CaseIterable {
    case global = "Основные", editor = "Редактор", pins = "Закреплённые", mouse = "Мышь", toolbar = "Панель"

    var commands: [KeyCommand] {
        switch self {
        case .global: KeyCommand.globals
        case .editor: KeyCommand.editor
        case .pins: KeyCommand.pins
        default: []
        }
    }

    var description: String {
        switch self {
        case .global: "Действуют во всех приложениях. Нажмите на сочетание, чтобы изменить его."
        case .editor: "Действуют при разметке. Во время ввода текста сочетания редактора отключены."
        case .pins: "Действуют, когда выбрано окно закреплённого снимка."
        case .mouse: "Выберите действия для значка в строке меню и для двойного щелчка по снимку."
        case .toolbar: "Перетаскивайте строки или используйте стрелки. Клавиши скрытых кнопок работают."
        }
    }
}

struct KeySettings: View {
    @Bindable var bindings: Bindings
    @Environment(\.colorScheme) private var scheme
    @State private var page: ControlPage = .global
    @State private var confirming = false
    @State private var filter = ""

    private var accent: Color {
        scheme == .dark ? Color(red: 0.39, green: 0.95, blue: 0.8) : Color(red: 0, green: 0.4, blue: 0.34)
    }

    var body: some View {
        VStack(spacing: 14) {
            Picker("Раздел", selection: $page) {
                ForEach(ControlPage.allCases, id: \.self) { item in Text(item.rawValue).tag(item) }
            }
            .labelsHidden().pickerStyle(.segmented)
            .onChange(of: page) {
                bindings.listen(nil)
                filter = ""
            }

            HStack(spacing: 8) {
                Image(systemName: bindings.warning == nil ? "info.circle" : "exclamationmark.triangle")
                    .foregroundStyle(bindings.warning == nil ? accent : .orange)
                    .accessibilityHidden(true)
                Text(instruction).font(.callout).foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
                Spacer(minLength: 0)
                if bindings.recording != nil {
                    Button("Отмена") { bindings.listen(nil) }.controlSize(.small)
                }
            }.frame(maxWidth: .infinity, minHeight: 34, alignment: .leading)

            switch page {
            case .toolbar: toolbar
            case .mouse: mouse
            default: shortcuts
            }

            HStack {
                Button("Сбросить всё…") {
                    bindings.listen(nil)
                    confirming = true
                }
                Spacer()
                Button("Готово") { bindings.hideSettings() }
                    .keyboardShortcut(.defaultAction)
            }
        }
        .padding(18)
        .tint(accent)
        .confirmationDialog("Вернуть стандартное управление?", isPresented: $confirming) {
            Button("Сбросить всё", role: .destructive) { bindings.reset() }
            Button("Отмена", role: .cancel) {}
        } message: {
            Text("Сочетания, действия мыши и порядок кнопок вернутся к исходным значениям.")
        }
    }

    private var instruction: String {
        if let message = bindings.warning { return message }
        if let id = bindings.recording, let action = KeyCommand.byID[id] {
            return "«\(action.label)». Нажмите новое сочетание или Esc для отмены."
        }
        return page.description
    }

    private var shortcuts: some View {
        VStack(spacing: 8) {
            if page == .editor {
                HStack(spacing: 7) {
                    Image(systemName: "magnifyingglass").foregroundStyle(.secondary)
                    TextField("Найти действие", text: $filter).textFieldStyle(.plain)
                    if !filter.isEmpty {
                        Button { filter = "" } label: { Image(systemName: "xmark.circle.fill") }
                            .buttonStyle(.plain).accessibilityLabel("Очистить поиск")
                    }
                }
                .padding(8)
                .background(.quaternary, in: .rect(cornerRadius: 9))
            }
            let commands = page.commands.filter { filter.isEmpty || $0.label.localizedCaseInsensitiveContains(filter) }
            List(commands) { spec in
                ShortcutRow(spec: spec, bindings: bindings, accent: accent)
                    .listRowSeparator(.hidden)
            }
            .listStyle(.inset)
            .overlay {
                if commands.isEmpty { Text("Действие не найдено").foregroundStyle(.secondary) }
            }
            .clipShape(.rect(cornerRadius: 12))
        }
    }

    private var toolbar: some View {
        List {
            ForEach(bindings.order, id: \.self) { id in
                if let spec = KeyCommand.byID[id], let index = bindings.order.firstIndex(of: id) {
                    HStack(spacing: 12) {
                        Image(systemName: "line.3.horizontal")
                            .foregroundStyle(.tertiary).accessibilityHidden(true)
                        Image(systemName: spec.symbol).foregroundStyle(accent).frame(width: 20)
                        Text(spec.label)
                        Spacer()
                        Button { bindings.move(IndexSet(integer: index), to: index - 1) } label: {
                            Image(systemName: "chevron.up").frame(width: 20, height: 24)
                        }.accessibilityLabel("Поднять «\(spec.label)»").disabled(index == 0)
                        Button { bindings.move(IndexSet(integer: index), to: index + 2) } label: {
                            Image(systemName: "chevron.down").frame(width: 20, height: 24)
                        }.accessibilityLabel("Опустить «\(spec.label)»").disabled(index == bindings.order.count - 1)
                        Toggle("Показывать «\(spec.label)»", isOn: Binding(
                            get: { bindings.visible.contains(id) },
                            set: { bindings.setVisible(id, $0) }
                        )).labelsHidden().toggleStyle(.switch).controlSize(.small)
                    }
                    .frame(minHeight: 34)
                    .buttonStyle(.borderless)
                    .listRowSeparator(.hidden)
                }
            }.onMove { bindings.move($0, to: $1) }
        }
        .listStyle(.inset)
        .clipShape(.rect(cornerRadius: 12))
    }

    private var mouse: some View {
        Form {
            Section("Значок в строке меню") {
                Picker("Левая кнопка", selection: $bindings.leftClick) { menuChoices }
                Picker("Правая кнопка", selection: $bindings.rightClick) { menuChoices }
            }
            Section("Двойной щелчок") {
                Picker("Область в режиме выделения", selection: $bindings.doubleClick) {
                    Text("Копировать").tag("copy")
                    Text("Сохранить").tag("save")
                    Text("Закрепить").tag("pin")
                    Text("Без действия").tag("none")
                }
                Picker("Закреплённый снимок", selection: $bindings.pinDoubleClick) {
                    Text("Исходный размер").tag("pinReset")
                    Text("Копировать").tag("pinCopy")
                    Text("Сохранить").tag("pinSave")
                    Text("Закрыть").tag("pinClose")
                    Text("Без действия").tag("none")
                }
            }
            Section("Кнопки на закреплённом снимке") {
                Picker("Первая кнопка", selection: $bindings.pinFirst) { pinChoices }
                Picker("Вторая кнопка", selection: $bindings.pinSecond) { pinChoices }
            }
            Text("Чтобы вернуться в меню, можно снова открыть приложение через Spotlight.")
                .font(.callout).foregroundStyle(.secondary)
        }.formStyle(.grouped)
    }

    @ViewBuilder private var pinChoices: some View {
        ForEach(KeyCommand.pins.filter { $0.id != "pinWindow" }) { spec in Text(spec.label).tag(spec.id) }
        Text("Скрыть").tag("none")
    }

    private var menuChoices: some View {
        ForEach(KeyCommand.globals) { spec in Text(spec.label).tag(spec.id) }
    }
}

private struct ShortcutRow: View {
    let spec: KeyCommand
    let bindings: Bindings
    let accent: Color

    var body: some View {
        let chord = bindings.chords[spec.id]
        let active = bindings.recording == spec.id
        HStack(spacing: 10) {
            Image(systemName: spec.symbol).foregroundStyle(accent).frame(width: 22).accessibilityHidden(true)
            Text(spec.label).lineLimit(2)
            Spacer(minLength: 8)
            Button {
                bindings.listen(active ? nil : spec.id)
            } label: {
                Text(active ? "Нажмите…" : chord?.keys.joined(separator: " ") ?? "Назначить")
                    .font(.system(size: 12, weight: .medium))
                    .foregroundStyle(active ? accent : (chord == nil ? Color.secondary : Color.primary))
                    .padding(.horizontal, 8)
                    .frame(minWidth: 108, minHeight: 27)
                    .background((active ? accent : .primary).opacity(active ? 0.13 : 0.06), in: .rect(cornerRadius: 7))
                    .overlay(RoundedRectangle(cornerRadius: 7).stroke(active ? accent : .clear, lineWidth: 1.5))
                    .contentShape(.rect(cornerRadius: 7))
            }
            .buttonStyle(.plain)
            .accessibilityLabel("Назначить сочетание «\(spec.label)»")
            .accessibilityValue(chord?.keys.joined() ?? "Нет")
            Button { bindings.assign(spec.id, nil) } label: {
                Image(systemName: "xmark.circle").frame(width: 22, height: 26)
            }
            .disabled(chord == nil)
            .help("Убрать сочетание")
            .accessibilityLabel("Убрать сочетание «\(spec.label)»")
            Button { bindings.assign(spec.id, spec.initial) } label: {
                Image(systemName: "arrow.counterclockwise").frame(width: 22, height: 26)
            }
            .disabled(chord == spec.initial)
            .help("Вернуть исходное сочетание")
            .accessibilityLabel("Восстановить сочетание «\(spec.label)»")
        }
        .frame(minHeight: 35)
        .buttonStyle(.borderless)
    }
}
