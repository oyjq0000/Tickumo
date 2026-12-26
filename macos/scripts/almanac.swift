// Read only the named constant tables from the Windows source at build time.
import Foundation

let folder = URL(fileURLWithPath: CommandLine.arguments[1])
let output = URL(fileURLWithPath: CommandLine.arguments[2])
var tables = [String:[String]]()
for (file, names) in [
    ("Almanac.cs", ["NayinTable","Officers","OfficerYi","OfficerJi","ZhiShenNames",
                     "ShaDir","XiShenDir","CaiShenDir","PengZuStems","PengZuBranches"]),
    ("CalendarData.cs", ["JiuNames","HouTable","XiuNames","XiuAnimals","XiuRegions","Quotes"])
] {
    let text = try String(contentsOf: folder.appendingPathComponent(file), encoding: .utf8)
    let literals = try NSRegularExpression(pattern: #""([^"\\]*)""#)
    for name in names {
        guard let start = text.range(of: " \(name) = {"),
              let end = text.range(of: "};",range: start.upperBound..<text.endIndex) else {
            fatalError("Missing Windows almanac table \(name)")
        }
        let body = String(text[start.upperBound..<end.lowerBound])
        let source = body as NSString
        tables[name] = literals.matches(in: body, range: NSRange(location: 0, length: source.length))
            .map { source.substring(with: $0.range(at: 1)) }
    }
}
let encoder = JSONEncoder()
encoder.outputFormatting = .sortedKeys
try encoder.encode(tables).write(to: output, options: .atomic)
