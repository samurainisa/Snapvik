import SwiftUI
import AppKit
import Carbon.HIToolbox
import Observation

enum KeyScope { case global, editor, pin }

struct KeyCommand: Identifiable {
    let id: String
    let label: String
    let symbol: String
    let initial: KeyChord?
    let scope: KeyScope
    let group: Int?

    init(_ id: String, _ label: String, _ symbol: String, _ initial: KeyChord? = nil,
         scope: KeyScope = .editor, group: Int? = nil) {
        self.id = id
        self.label = label
        self.symbol = symbol
        self.initial = initial
        self.scope = scope
        self.group = group
    }

    static let globals: [KeyCommand] = [
        .init("area", "Снимок области", "viewfinder", KeyChord.legacy[0], scope: .global),
        .init("window", "Снимок окна", "macwindow", scope: .global),
        .init("display", "Весь экран", "display", scope: .global),
        .init("menu", "Меню приложения", "menubar.rectangle", scope: .global),
        .init("open", "Открыть файл", "photo", scope: .global),
        .init("quick", "Сразу в буфер", "doc.on.clipboard", scope: .global),
        .init("timer", "Переключить таймер", "timer", scope: .global),
        .init("settings", "Настройки", "gearshape", scope: .global),
        .init("bindings", "Управление", "keyboard", scope: .global),
        .init("updates", "Обновления и отзыв", "arrow.down.circle", scope: .global),
        .init("closePins", "Закрыть закреплённые снимки", "pin.slash", scope: .global)
    ]

    static let toolbar: [KeyCommand] = [
        .init("select", "Выделение", "cursorarrow", .init(kVK_ANSI_V), group: 0),
        .init("pen", "Карандаш", "pencil", .init(kVK_ANSI_P), group: 0),
        .init("line", "Линия", "line.diagonal", .init(kVK_ANSI_L), group: 0),
        .init("arrow", "Стрелка", "arrow.up.right", .init(kVK_ANSI_A), group: 0),
        .init("box", "Прямоугольник", "rectangle", .init(kVK_ANSI_R), group: 0),
        .init("highlight", "Маркер", "highlighter", .init(kVK_ANSI_H), group: 0),
        .init("text", "Текст", "textformat", .init(kVK_ANSI_T), group: 0),
        .init("redact", "Скрыть данные", "eye.slash", .init(kVK_ANSI_X), group: 0),
        .init("number", "Номер", "1.circle", .init(kVK_ANSI_N), group: 0),
        .init("color", "Цвет", "circle.lefthalf.filled", group: 1),
        .init("width", "Толщина линии", "lineweight", group: 1),
        .init("undo", "Отменить", "arrow.uturn.backward", .init(kVK_ANSI_Z, .command), group: 2),
        .init("redo", "Повторить", "arrow.uturn.forward", .init(kVK_ANSI_Z, [.command, .shift]), group: 2),
        .init("pin", "Закрепить поверх окон", "pin", .init(kVK_ANSI_P, .command), group: 3),
        .init("save", "Сохранить", "square.and.arrow.down", .init(kVK_ANSI_S, .command), group: 3),
        .init("copy", "Копировать", "doc.on.doc", .init(kVK_ANSI_C, .command), group: 3),
        .init("cancel", "Закрыть", "xmark", .init(kVK_Escape), group: 4)
    ]

    static let editor: [KeyCommand] = toolbar + [
        .init("confirm", "Копировать · второе сочетание", "return", .init(kVK_Return)),
        .init("confirmNum", "Копировать · третье сочетание", "return", .init(kVK_ANSI_KeypadEnter)),
        .init("toolbar", "Показать или скрыть панель", "rectangle.bottomthird.inset.filled", .init(kVK_Tab)),
        .init("all", "Выделить всё", "selection.pin.in.out", .init(kVK_ANSI_A, .command)),
        .init("full", "Весь экран до выделения", "display", .init(kVK_Space)),
        .init("close", "Закрыть редактор", "xmark.circle", .init(kVK_ANSI_W, .command)),
        .init("clear", "Удалить пометки", "trash", .init(kVK_Delete)),
        .init("clearForward", "Удалить пометки · второе сочетание", "trash", .init(kVK_ForwardDelete)),
        .init("left", "Влево на 1 пиксель", "arrow.left", .init(kVK_LeftArrow)),
        .init("right", "Вправо на 1 пиксель", "arrow.right", .init(kVK_RightArrow)),
        .init("up", "Вверх на 1 пиксель", "arrow.up", .init(kVK_UpArrow)),
        .init("down", "Вниз на 1 пиксель", "arrow.down", .init(kVK_DownArrow)),
        .init("left10", "Влево на 10 пикселей", "arrow.left.to.line", .init(kVK_LeftArrow, .shift)),
        .init("right10", "Вправо на 10 пикселей", "arrow.right.to.line", .init(kVK_RightArrow, .shift)),
        .init("up10", "Вверх на 10 пикселей", "arrow.up.to.line", .init(kVK_UpArrow, .shift)),
        .init("down10", "Вниз на 10 пикселей", "arrow.down.to.line", .init(kVK_DownArrow, .shift))
    ]

    static let pins: [KeyCommand] = [
        .init("pinCopy", "Копировать", "doc.on.doc", .init(kVK_ANSI_C, .command), scope: .pin),
        .init("pinSave", "Сохранить", "square.and.arrow.down", .init(kVK_ANSI_S, .command), scope: .pin),
        .init("pinClose", "Закрыть", "xmark", .init(kVK_Escape), scope: .pin),
        .init("pinWindow", "Закрыть окно", "xmark.circle", .init(kVK_ANSI_W, .command), scope: .pin),
        .init("pinReset", "Исходный размер", "arrow.up.left.and.arrow.down.right", .init(kVK_ANSI_0, .command), scope: .pin),
        .init("zoomIn", "Увеличить", "plus.magnifyingglass", .init(kVK_ANSI_Equal, .command), scope: .pin),
        .init("zoomOut", "Уменьшить", "minus.magnifyingglass", .init(kVK_ANSI_Minus, .command), scope: .pin)
    ]

    static let all = globals + editor + pins
    static let byID = Dictionary(uniqueKeysWithValues: all.map { ($0.id, $0) })
    static let defaultOrder = toolbar.map(\.id)
    static let defaults = Dictionary(uniqueKeysWithValues: all.compactMap { command in
        command.initial.map { (command.id, $0) }
    })
}

/// Keep just the overrides so new defaults can be added without invalidating older profiles.
private struct KeyProfile: Codable {
    var overrides: [String: KeyChord] = [:]
    var disabled: Set<String> = []
    var order: [String] = KeyCommand.defaultOrder
    var hidden: Set<String> = []
    var leftClick = "menu"
    var rightClick = "area"
    var doubleClick = "copy"
    var pinDoubleClick = "pinReset"
    var pinFirst: String?
    var pinSecond: String?

    mutating func set(_ id: String, _ chord: KeyChord?) {
        if chord == nil { disabled.insert(id) }
        else { disabled.remove(id) }
        overrides[id] = chord == KeyCommand.defaults[id] ? nil : chord
    }

    mutating func normalize() {
        var seen = Set<String>()
        order = (order + KeyCommand.defaultOrder).filter { KeyCommand.defaultOrder.contains($0) && seen.insert($0).inserted }
        hidden.formIntersection(KeyCommand.defaultOrder)
        if KeyCommand.byID[leftClick]?.scope != .global { leftClick = "menu" }
        if KeyCommand.byID[rightClick]?.scope != .global { rightClick = "area" }
        if !["copy", "save", "pin", "none"].contains(doubleClick) { doubleClick = "copy" }
        if !["pinReset", "pinCopy", "pinSave", "pinClose", "none"].contains(pinDoubleClick) { pinDoubleClick = "pinReset" }
        if let pinFirst, pinFirst != "none", KeyCommand.byID[pinFirst]?.scope != .pin { self.pinFirst = nil }
        if let pinSecond, pinSecond != "none", KeyCommand.byID[pinSecond]?.scope != .pin { self.pinSecond = nil }
    }
}

@MainActor @Observable
final class Bindings {
    static let shared = Bindings()
    private static let storeKey = "controlProfile.v2"
    private let defaults: UserDefaults
    private var profile: KeyProfile
    @ObservationIgnored private var globals: GlobalKeys?
    @ObservationIgnored private var settings: KeySettingsWindow?
    @ObservationIgnored var onChange: (() -> Void)?
    private(set) var warning: String?
    private(set) var recording: String?
    private(set) var chords: [String: KeyChord] = [:]

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        var value = KeyProfile()
        if let data = defaults.data(forKey: Self.storeKey), let stored = try? JSONDecoder().decode(KeyProfile.self, from: data) {
            value = stored
        } else {
            let legacy = defaults.integer(forKey: "shortcut")
            if KeyChord.legacy.indices.contains(legacy) { value.set("area", KeyChord.legacy[legacy]) }
        }
        value.normalize()
        profile = value
        load()
    }

    private func load() {
        chords = [:]
        warning = nil
        for spec in KeyCommand.all where !profile.disabled.contains(spec.id) {
            guard let chord = profile.overrides[spec.id] ?? spec.initial, chord.supported,
                  spec.scope != .global || chord.validGlobal, conflict(spec, chord) == nil else { continue }
            chords[spec.id] = chord
        }
        guard let globals else { return }
        for spec in KeyCommand.globals {
            guard let chord = chords[spec.id], !globals.set(spec.id, to: chord) else { continue }
            chords[spec.id] = nil
            if spec.id == "area", let next = KeyChord.legacy.first(where: { conflict(spec, $0) == nil && globals.set("area", to: $0) }) {
                chords["area"] = next
                warning = "Для снимка области временно выбрано \(next.keys.joined())."
            } else {
                warning = "Не удалось включить сочетание «\(spec.label)». Выберите другое."
            }
        }
    }

    func start(_ perform: @escaping (String) -> Void) {
        globals = GlobalKeys()
        globals?.pressed = { [weak self] id, chord in
            guard let self else { return }
            if self.recording != nil { self.record(chord) }
            else { perform(id) }
        }
        load()
        onChange?()
    }

    func showSettings() {
        if settings == nil { settings = KeySettingsWindow(bindings: self) }
        NSApp.activate(ignoringOtherApps: true)
        settings?.makeKeyAndOrderFront(nil)
    }

    func hideSettings() { settings?.orderOut(nil) }

    func keys(_ command: String) -> [String] { chords[command]?.keys ?? [] }
    func label(_ command: String) -> String { keys(command).joined() }

    func help(_ command: String) -> String {
        let title = KeyCommand.byID[command]?.label ?? command
        let primary = label(command)
        let alternate = command == "copy" ? label("confirm") : ""
        let shortcuts = [primary, alternate].filter { !$0.isEmpty }.joined(separator: " или ")
        return shortcuts.isEmpty ? title : "\(title)   \(shortcuts)"
    }

    func action(_ event: NSEvent, in scope: KeyScope) -> String? {
        let key = KeyChord(event)
        return chords.first { $0.value == key && KeyCommand.byID[$0.key]?.scope == scope }?.key
    }

    private func conflict(_ spec: KeyCommand, _ chord: KeyChord) -> KeyCommand? {
        KeyCommand.all.first {
            $0.id != spec.id && chords[$0.id] == chord && ($0.scope == spec.scope || $0.scope == .global || spec.scope == .global)
        }
    }

    func listen(_ command: String?) {
        recording = command
        warning = nil
    }

    func record(_ chord: KeyChord) {
        guard let id = recording else { return }
        if chord == KeyChord(kVK_Escape) { listen(nil); return }
        _ = assign(id, chord)
    }

    @discardableResult
    func assign(_ id: String, _ chord: KeyChord?) -> Bool {
        guard let spec = KeyCommand.byID[id] else { return false }
        if let chord {
            if !chord.supported {
                warning = "Эту клавишу записать не удалось. Попробуйте другую."
                return false
            }
            if spec.scope == .global && !chord.validGlobal {
                warning = "Добавьте ⌘, ⌥ или ⌃ к клавише либо выберите F1–F20."
                return false
            }
            if let other = conflict(spec, chord) {
                warning = "Сочетание \(chord.keys.joined()) уже назначено для «\(other.label)»."
                return false
            }
        }
        if spec.scope == .global, let globals, !globals.set(id, to: chord) {
            warning = "macOS не приняла сочетание. Попробуйте другое."
            return false
        }
        chords[id] = chord
        profile.set(id, chord)
        listen(nil)
        save()
        return true
    }

    var order: [String] { profile.order }
    var visible: [String] { order.filter { !profile.hidden.contains($0) } }

    func setVisible(_ id: String, _ visible: Bool) {
        guard KeyCommand.defaultOrder.contains(id) else { return }
        if visible { profile.hidden.remove(id) }
        else { profile.hidden.insert(id) }
        save()
    }

    func move(_ from: IndexSet, to target: Int) {
        profile.order.move(fromOffsets: from, toOffset: target)
        save()
    }

    var leftClick: String {
        get { profile.leftClick }
        set { profile.leftClick = newValue; save() }
    }
    var rightClick: String {
        get { profile.rightClick }
        set { profile.rightClick = newValue; save() }
    }
    var doubleClick: String {
        get { profile.doubleClick }
        set { profile.doubleClick = newValue; save() }
    }
    var pinDoubleClick: String {
        get { profile.pinDoubleClick }
        set { profile.pinDoubleClick = newValue; save() }
    }

    var pinFirst: String {
        get { profile.pinFirst ?? "pinCopy" }
        set {
            if newValue != "none" && newValue == pinSecond { profile.pinSecond = pinFirst }
            profile.pinFirst = newValue
            save()
        }
    }

    var pinSecond: String {
        get { profile.pinSecond ?? "pinClose" }
        set {
            if newValue != "none" && newValue == pinFirst { profile.pinFirst = pinSecond }
            profile.pinSecond = newValue
            save()
        }
    }

    func reset() {
        recording = nil
        if let globals {
            for command in KeyCommand.globals { _ = globals.set(command.id, to: nil) }
        }
        profile = KeyProfile()
        load()
        save()
    }

    private func save() {
        if let data = try? JSONEncoder().encode(profile) { defaults.set(data, forKey: Self.storeKey) }
        onChange?()
    }
}
