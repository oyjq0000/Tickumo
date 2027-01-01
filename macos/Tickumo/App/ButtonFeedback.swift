import SwiftUI

/// App-local input mode. Navigation can move a window's first responder even
/// on a click. Keep the responder and its actions intact in either mode.
@MainActor
final class NavigationInput: ObservableObject {
    static let shared = NavigationInput()
    @Published private(set) var keyboard = false

    func receive(_ type: NSEvent.EventType, key: UInt16? = nil) {
        switch type {
        case .leftMouseDown, .rightMouseDown, .otherMouseDown:
            if keyboard { keyboard = false }
        case .keyDown:
            // Tab (including Shift-Tab), Space, Return and directional navigation.
            if let key, [48, 49, 36, 76, 123, 124, 125, 126].contains(key), !keyboard { keyboard = true }
        default: break
        }
    }
}

private struct NavigationRing: View {
    @ObservedObject var input = NavigationInput.shared
    @Environment(\.tickumoAccent) private var accent
    @Environment(\.colorScheme) private var scheme
    @Environment(\.controlActiveState) private var activity
    let radius: CGFloat
    let inset: CGFloat

    var body: some View {
        if input.keyboard && activity == .key {
            RoundedRectangle(cornerRadius: radius, style: .continuous)
                .strokeBorder(Palette(dark: scheme == .dark, accent: accent).violet, lineWidth: 2)
                .padding(inset)
                .allowsHitTesting(false).accessibilityHidden(true)
        }
    }
}

@available(macOS 14, *)
private struct ButtonFocus: ViewModifier {
    @FocusState private var focused: Bool
    @Environment(\.accessibilityVoiceOverEnabled) private var voiceOver
    @Environment(\.colorSchemeContrast) private var contrast
    let radius: CGFloat
    let inset: CGFloat

    func body(content: Content) -> some View {
        let native = voiceOver || contrast == .increased
        content.focused($focused)
            .focusEffectDisabled(!native)
            .overlay { if focused && !native { NavigationRing(radius: radius, inset: inset) } }
    }
}

struct QuietButtonStyle: ButtonStyle {
    var hover = true
    var radius: CGFloat = 8

    func makeBody(configuration: Configuration) -> some View {
        LabelView(configuration: configuration, hover: hover, radius: radius)
    }

    private struct LabelView: View {
        let configuration: ButtonStyle.Configuration
        let hover: Bool
        let radius: CGFloat
        @State private var hovering = false
        @Environment(\.tickumoAccent) private var accent
        @Environment(\.colorScheme) private var scheme
        @Environment(\.isEnabled) private var enabled

        var body: some View {
            configuration.label
                .opacity(enabled ? (configuration.isPressed ? 0.68 : 1) : 0.46)
                .background {
                    if enabled && hover && (hovering || configuration.isPressed) {
                        RoundedRectangle(cornerRadius: radius, style: .continuous)
                            .fill(Palette(dark: scheme == .dark, accent: accent).wash)
                            .allowsHitTesting(false)
                    }
                }
                .onHover { hovering = $0 }
        }
    }
}

extension View {
    /// Apply only to individual custom buttons. Fields, pickers and system
    /// confirmation controls always keep their native focus treatment.
    @ViewBuilder func buttonFocus(radius: CGFloat = 8, inset: CGFloat = -3) -> some View {
        if #available(macOS 14, *) { modifier(ButtonFocus(radius: radius, inset: inset)) }
        else { self }
    }

    func quietButton(hover: Bool = true, radius: CGFloat = 8, inset: CGFloat = -3) -> some View {
        buttonStyle(QuietButtonStyle(hover: hover, radius: radius)).buttonFocus(radius: radius, inset: inset)
    }
}
