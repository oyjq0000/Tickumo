import Carbon.HIToolbox

/// Register only the requested chords. No event tap or accessibility permission is needed.
@MainActor
final class DesktopKeys {
    static let codes: [String: Int] = [
        "A": kVK_ANSI_A, "B": kVK_ANSI_B, "C": kVK_ANSI_C, "D": kVK_ANSI_D,
        "E": kVK_ANSI_E, "F": kVK_ANSI_F, "G": kVK_ANSI_G, "H": kVK_ANSI_H,
        "I": kVK_ANSI_I, "J": kVK_ANSI_J, "K": kVK_ANSI_K, "L": kVK_ANSI_L,
        "M": kVK_ANSI_M, "N": kVK_ANSI_N, "O": kVK_ANSI_O, "P": kVK_ANSI_P,
        "Q": kVK_ANSI_Q, "R": kVK_ANSI_R, "S": kVK_ANSI_S, "T": kVK_ANSI_T,
        "U": kVK_ANSI_U, "V": kVK_ANSI_V, "W": kVK_ANSI_W, "X": kVK_ANSI_X,
        "Y": kVK_ANSI_Y, "Z": kVK_ANSI_Z
    ]
    private var handler: EventHandlerRef?
    private var registrations = [EventHotKeyRef]()
    var action: ((UInt32) -> Void)?

    func register(peek: String, quick: String, calendar: String) -> String {
        for key in registrations { UnregisterEventHotKey(key) }
        registrations.removeAll()
        if peek.isEmpty && quick.isEmpty && calendar.isEmpty { return "" }
        if handler == nil {
            var type = EventTypeSpec(eventClass: OSType(kEventClassKeyboard), eventKind: UInt32(kEventHotKeyPressed))
            let status = InstallEventHandler(GetApplicationEventTarget(), { _, event, context in
                var key = EventHotKeyID()
                guard let context, let event,
                      GetEventParameter(event, EventParamName(kEventParamDirectObject), EventParamType(typeEventHotKeyID),
                                        nil, MemoryLayout<EventHotKeyID>.size, nil, &key) == noErr,
                      key.signature == 0x5469636B else { return OSStatus(eventNotHandledErr) }
                let owner = Unmanaged<DesktopKeys>.fromOpaque(context).takeUnretainedValue()
                let id = key.id
                DispatchQueue.main.async { owner.action?(id) }
                return noErr
            }, 1, &type, Unmanaged.passUnretained(self).toOpaque(), &handler)
            if status != noErr { return "无法启用全局快捷键，可从菜单栏右键菜单操作。" }
        }
        var errors = [String]()
        for (index, letter) in [peek, quick, calendar].enumerated() {
            guard let code = Self.codes[letter] else { continue }
            var key: EventHotKeyRef?
            let id = EventHotKeyID(signature: 0x5469636B, id: UInt32(index))
            let result = RegisterEventHotKey(UInt32(code), UInt32(controlKey | optionKey), id,
                                             GetApplicationEventTarget(), 0, &key)
            if result == noErr, let key { registrations.append(key) }
            else { errors.append("⌃⌥" + letter) }
        }
        return errors.isEmpty ? "" : errors.joined(separator: "、") + " 已被占用或不可用，请换一个组合。"
    }

    deinit {
        for key in registrations { UnregisterEventHotKey(key) }
        if let handler { RemoveEventHandler(handler) }
    }
}
