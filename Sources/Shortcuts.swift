import AppKit
import Carbon.HIToolbox

enum Shortcut: Int, CaseIterable {
    case commandTwo, optionS, controlS, commandOne, optionCommandS

    var keys: [String] {
        switch self {
        case .commandTwo: ["⇧", "⌘", "2"]
        case .optionS: ["⌥", "⇧", "S"]
        case .controlS: ["⌃", "⇧", "S"]
        case .commandOne: ["⇧", "⌘", "1"]
        case .optionCommandS: ["⌥", "⌘", "S"]
        }
    }

    var code: UInt32 {
        switch self {
        case .commandTwo: UInt32(kVK_ANSI_2)
        case .commandOne: UInt32(kVK_ANSI_1)
        default: UInt32(kVK_ANSI_S)
        }
    }

    var modifiers: UInt32 {
        switch self {
        case .commandTwo, .commandOne: UInt32(shiftKey | cmdKey)
        case .optionS: UInt32(optionKey | shiftKey)
        case .controlS: UInt32(controlKey | shiftKey)
        case .optionCommandS: UInt32(optionKey | cmdKey)
        }
    }
}

/// Register only the specific shortcut. No keyboard event tap or accessibility access.
final class GlobalShortcut {
    var pressed: (() -> Void)?
    private var handler: EventHandlerRef?
    private var current: EventHotKeyRef?
    private var generation: UInt32 = 0

    init() {
        var spec = EventTypeSpec(eventClass: OSType(kEventClassKeyboard), eventKind: UInt32(kEventHotKeyPressed))
        InstallEventHandler(GetApplicationEventTarget(), { _, event, context in
            guard let context, let event else { return OSStatus(eventNotHandledErr) }
            let owner = Unmanaged<GlobalShortcut>.fromOpaque(context).takeUnretainedValue()
            var id = EventHotKeyID()
            let status = GetEventParameter(event, EventParamName(kEventParamDirectObject),
                                           EventParamType(typeEventHotKeyID), nil,
                                           MemoryLayout<EventHotKeyID>.size, nil, &id)
            guard status == noErr, id.signature == 0x53414456, id.id == owner.generation
            else { return OSStatus(eventNotHandledErr) }
            owner.pressed?()
            return noErr
        }, 1, &spec, Unmanaged.passUnretained(self).toOpaque(), &handler)
    }

    func register(_ shortcut: Shortcut) -> Bool {
        guard handler != nil else { return false }
        let id = EventHotKeyID(signature: 0x53414456, id: generation &+ 1)
        var newRef: EventHotKeyRef?
        guard RegisterEventHotKey(shortcut.code, shortcut.modifiers, id,
                                  GetApplicationEventTarget(), 0, &newRef) == noErr else { return false }
        if let current { UnregisterEventHotKey(current) }
        current = newRef
        generation = id.id
        return true
    }

    deinit {
        if let current { UnregisterEventHotKey(current) }
        if let handler { RemoveEventHandler(handler) }
    }
}
