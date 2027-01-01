import SwiftUI

struct MenuFormatSheet: View {
    @ObservedObject var model: ClockModel
    let palette: Palette
    @State private var draft: MenuFormat
    @State private var revision = 0

    private func replace(_ value: MenuFormat) {
        draft = value
        revision += 1
    }

    init(model: ClockModel, palette: Palette) {
        self.model = model
        self.palette = palette
        _draft = State(initialValue: model.options.menu.format ?? MenuFormat())
    }

    private var preview: MenuContent {
        var style = model.options.menu
        style.mode = .format
        style.format = draft
        return model.menuContent(style)
    }

    var body: some View {
        let sample = preview
        SettingsSheet(title: "自定义菜单栏", icon: "textformat", disabled: draft.issue != nil, commit: {
            guard draft.issue == nil else { return }
            var style = model.options.menu
            style.mode = .format
            style.format = draft
            model.options.menu = style
        }) {
            VStack(spacing: 8) {
                if let issue = draft.issue {
                    Text(issue).font(.callout).foregroundStyle(palette.orange)
                        .fixedSize(horizontal: false, vertical: true)
                } else {
                    MenuPreview(content: sample)
                    if sample.title.isEmpty {
                        Text("今天没有对应内容，保留图标。").font(.caption)
                    } else if MenuDisplay.width(sample) > 215 {
                        Text("文字较长，建议分成两行或减少字段。").font(.caption).foregroundStyle(palette.orange)
                    }
                }
            }.frame(maxWidth: .infinity, minHeight: 58)
                .padding(6).background(palette.wash, in: RoundedRectangle(cornerRadius: 10))
            VStack(spacing: 16) {
                FormatRow(label: "第一行", value: $draft.top)
                FormatRow(label: "第二行", value: $draft.bottom)
            }.id(revision)
            Text("可输入中文和分隔符。选中文字后插入字段可替换选区。第二行留空时只显示一行。")
                .font(.callout).foregroundStyle(palette.subtle).fixedSize(horizontal: false, vertical: true)
            HStack {
                Menu("套用模板") {
                    Button("简洁") { replace(MenuFormat(top: "HH:mm", bottom: "")) }
                    Button("含秒时间与公历") { replace(MenuFormat(top: "HH:mm:ss {星期}", bottom: "yyyy-MM-dd")) }
                    Button("中式") { replace(MenuFormat(top: "HH:mm", bottom: "{干支年} {农历}")) }
                    Button("公历与农历") { replace(MenuFormat()) }
                }.fixedSize()
                Spacer()
                Button("交换两行") { replace(MenuFormat(top: draft.bottom, bottom: draft.top)) }
                    .disabled(draft.bottom.isEmpty)
            }
        }
    }
}

private struct FormatRow: View {
    let label: String
    @Binding var value: String
    @StateObject private var insertion = FormatInsertion()

    var body: some View {
        HStack(spacing: 10) {
            Text(label)
            FormatInput(label: label, value: $value, insertion: insertion).frame(height: 24)
            Menu("插入") {
                ForEach(MenuFormat.fields, id: \.1) { field in
                    Button(field.0 + "   " + field.1) { insertion.insert(field.1) }
                }
            }.fixedSize().accessibilityLabel("在" + label + "插入字段")
        }
    }
}

/// AppKit shares a field editor between text fields. Snapshot its UTF-16
/// selection before a menu click moves focus, including an empty caret.
@MainActor
final class FormatInsertion: NSObject, ObservableObject, NSTextFieldDelegate {
    weak var field: NSTextField?
    var selection: NSRange?
    var changed: ((String) -> Void)?

    override init() {
        super.init()
        // An untouched selection produces no controlTextDidBeginEditing.
        NotificationCenter.default.addObserver(self, selector: #selector(selectionChanged),
            name: NSTextView.didChangeSelectionNotification, object: nil)
    }

    @objc private func selectionChanged(_ note: Notification) {
        guard let editor = note.object as? NSTextView, editor === field?.currentEditor() else { return }
        selection = editor.selectedRange()
    }

    func reset(_ text: String) {
        selection = nil
        field?.stringValue = text
        field?.currentEditor()?.selectedRange = NSRange(location: (text as NSString).length, length: 0)
    }

    func controlTextDidChange(_ obj: Notification) {
        if let field { changed?(field.stringValue) }
    }

    func insert(_ token: String) {
        guard let field else { return }
        let size = (field.stringValue as NSString).length
        let saved = field.currentEditor()?.selectedRange ?? selection
        let range = saved.flatMap { Range($0, in: field.stringValue) == nil ? nil : $0 } ?? NSRange(location: size, length: 0)
        field.window?.makeFirstResponder(field)
        guard let editor = field.currentEditor() as? NSTextView else { return }
        editor.insertText(token, replacementRange: range)
    }
}

private struct FormatInput: NSViewRepresentable {
    let label: String
    @Binding var value: String
    let insertion: FormatInsertion

    func makeNSView(context: Context) -> NSTextField {
        let field = NSTextField(string: value)
        field.usesSingleLineMode = true
        field.lineBreakMode = .byClipping
        field.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
        field.setAccessibilityLabel(label)
        field.delegate = insertion
        insertion.field = field
        return field
    }

    static func dismantleNSView(_ field: NSTextField, coordinator: ()) {
        if let insertion = field.delegate as? FormatInsertion {
            insertion.changed = nil
            insertion.field = nil
            NotificationCenter.default.removeObserver(insertion)
        }
        field.delegate = nil
    }

    func updateNSView(_ field: NSTextField, context: Context) {
        let binding = $value
        insertion.changed = { binding.wrappedValue = $0 }
        if field.stringValue != value {
            insertion.reset(value)
        }
    }
}
