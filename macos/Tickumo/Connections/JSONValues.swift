import Foundation

typealias JSONObject = [String: Any]

extension Dictionary where Key == String, Value == Any {
    func text(_ key: String) -> String { (self[key] as? String ?? "").trimmingCharacters(in: .whitespacesAndNewlines) }
    func bool(_ key: String) -> Bool? {
        guard let number = self[key] as? NSNumber, CFGetTypeID(number) == CFBooleanGetTypeID() else { return nil }
        return number.boolValue
    }
    func number(_ key: String) -> Double? {
        guard bool(key) == nil, let n = (self[key] as? NSNumber)?.doubleValue ?? Double(text(key)), n.isFinite else { return nil }
        return n
    }
    func object(_ key: String) -> JSONObject { self[key] as? JSONObject ?? [:] }
    func objects(_ key: String) -> [JSONObject] { (self[key] as? [Any] ?? []).compactMap { $0 as? JSONObject } }
}
