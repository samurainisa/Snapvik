import AppKit
import Carbon.HIToolbox

/// Match the physical key so shortcuts survive keyboard layout changes.
struct KeyChord: Hashable, Codable {
    let code: UInt16
    let flags: UInt
    private static let modifiers: NSEvent.ModifierFlags = [.control, .option, .shift, .command]

    init(_ code: Int, _ modifiers: NSEvent.ModifierFlags = []) {
        self.code = UInt16(code)
        flags = modifiers.intersection(Self.modifiers).rawValue
    }

    init(_ event: NSEvent) {
        self.init(Int(event.keyCode), event.modifierFlags)
    }

    private var mask: NSEvent.ModifierFlags { NSEvent.ModifierFlags(rawValue: flags) }
    var supported: Bool { Self.labels[code] != nil && mask.subtracting(Self.modifiers).isEmpty }
    var validGlobal: Bool {
        !mask.intersection([.command, .control, .option]).isEmpty || Self.functions.contains(code)
    }

    var keys: [String] {
        var result: [String] = []
        if mask.contains(.control) { result.append("⌃") }
        if mask.contains(.option) { result.append("⌥") }
        if mask.contains(.shift) { result.append("⇧") }
        if mask.contains(.command) { result.append("⌘") }
        result.append(Self.labels[code] ?? "?")
        return result
    }

    fileprivate var carbonFlags: UInt32 {
        var value = 0
        if mask.contains(.control) { value |= controlKey }
        if mask.contains(.option) { value |= optionKey }
        if mask.contains(.shift) { value |= shiftKey }
        if mask.contains(.command) { value |= cmdKey }
        return UInt32(value)
    }

    // Preserve the five preset choices from the original preferences.
    static let legacy = [KeyChord(kVK_ANSI_2, [.shift, .command]), KeyChord(kVK_ANSI_S, [.shift, .option]),
                         KeyChord(kVK_ANSI_S, [.shift, .control]), KeyChord(kVK_ANSI_1, [.shift, .command]),
                         KeyChord(kVK_ANSI_S, [.option, .command])]
    private static let functions: [UInt16] = [122, 120, 99, 118, 96, 97, 98, 100, 101, 109,
                                               103, 111, 105, 107, 113, 106, 64, 79, 80, 90]
    private static let labels: [UInt16: String] = {
        var values: [UInt16: String] = [
            0:"A", 1:"S", 2:"D", 3:"F", 4:"H", 5:"G", 6:"Z", 7:"X", 8:"C", 9:"V", 10:"§", 11:"B",
            12:"Q", 13:"W", 14:"E", 15:"R", 16:"Y", 17:"T", 18:"1", 19:"2", 20:"3", 21:"4", 22:"6",
            23:"5", 24:"=", 25:"9", 26:"7", 27:"−", 28:"8", 29:"0", 30:"]", 31:"O", 32:"U", 33:"[",
            34:"I", 35:"P", 36:"↩", 37:"L", 38:"J", 39:"'", 40:"K", 41:";", 42:"\\", 43:",", 44:"/",
            45:"N", 46:"M", 47:".", 48:"Tab", 49:"Пробел", 50:"`", 51:"⌫", 53:"Esc", 65:"Num .",
            67:"Num ×", 69:"Num +", 71:"Clear", 75:"Num ÷", 76:"Num ↩", 78:"Num −", 81:"Num =",
            82:"Num 0", 83:"Num 1", 84:"Num 2", 85:"Num 3", 86:"Num 4", 87:"Num 5", 88:"Num 6",
            89:"Num 7", 91:"Num 8", 92:"Num 9", 114:"Help", 115:"Home", 116:"PgUp", 117:"⌦",
            119:"End", 121:"PgDn", 123:"←", 124:"→", 125:"↓", 126:"↑"
        ]
        for (index, code) in functions.enumerated() { values[code] = "F\(index + 1)" }
        return values
    }()
}

/// Register individual shortcuts only. No global keyboard monitor or accessibility access.
final class GlobalKeys {
    private struct Registration {
        let handle: EventHotKeyRef
        let generation: UInt32
        let chord: KeyChord
    }
    private var current: [String: Registration] = [:]
    private var generation: UInt32 = 0
    private var handler: EventHandlerRef?
    var pressed: ((String, KeyChord) -> Void)?

    init() {
        var spec = EventTypeSpec(eventClass: OSType(kEventClassKeyboard), eventKind: UInt32(kEventHotKeyPressed))
        InstallEventHandler(GetApplicationEventTarget(), { _, event, context in
            guard let context, let event else { return OSStatus(eventNotHandledErr) }
            let owner = Unmanaged<GlobalKeys>.fromOpaque(context).takeUnretainedValue()
            var id = EventHotKeyID()
            let status = GetEventParameter(event, EventParamName(kEventParamDirectObject),
                                           EventParamType(typeEventHotKeyID), nil,
                                           MemoryLayout<EventHotKeyID>.size, nil, &id)
            guard status == noErr, id.signature == 0x53414456,
                  let match = owner.current.first(where: { $0.value.generation == id.id })
            else { return OSStatus(eventNotHandledErr) }
            owner.pressed?(match.key, match.value.chord)
            return noErr
        }, 1, &spec, Unmanaged.passUnretained(self).toOpaque(), &handler)
    }

    /// Keep a working registration until its replacement has been accepted.
    func set(_ command: String, to chord: KeyChord?) -> Bool {
        if current[command]?.chord == chord { return true }
        var replacement: Registration?
        if let chord {
            guard handler != nil else { return false }
            generation &+= 1
            let id = EventHotKeyID(signature: 0x53414456, id: generation)
            var ref: EventHotKeyRef?
            let result = RegisterEventHotKey(UInt32(chord.code), chord.carbonFlags, id,
                                              GetApplicationEventTarget(), OptionBits(kEventHotKeyExclusive), &ref)
            guard result == noErr, let ref else { return false }
            replacement = Registration(handle: ref, generation: generation, chord: chord)
        }
        if let old = current[command] { UnregisterEventHotKey(old.handle) }
        current[command] = replacement
        return true
    }

    deinit {
        for entry in current.values { UnregisterEventHotKey(entry.handle) }
        if let handler { RemoveEventHandler(handler) }
    }
}
