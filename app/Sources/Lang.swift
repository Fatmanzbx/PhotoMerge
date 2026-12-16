import Foundation

/// The language PhotoMerge speaks: English, or Simplified Chinese.
///
/// Every sentence shown to a person is written in English in the source and wrapped
/// in `L(...)`. The English *is* the key: in English nothing is looked up and nothing
/// changes. In Chinese the key — the English with each interpolation replaced by
/// `{0}`, `{1}`, … in order — is looked up in `zh-Hans.json`, and the values are put
/// back where the Chinese places them. A Chinese sentence may leave a placeholder
/// out: English plural endings ("photo\(n == 1 ? "" : "s")") are interpolations too,
/// and Chinese has no use for them. A sentence with no translation stays English.
///
/// Values the catalog stores and the code compares — where a date came from, why a
/// copy was kept — stay English on disk and are translated only when shown (`Ldyn`).
///
/// The choice is read once, at launch; switching relaunches the app (`Lang.switchTo`).
enum Lang {
    enum Choice: String, CaseIterable { case system, en, zhHans = "zh-Hans" }

    static let defaultsKey = "PMLanguage"

    /// What the person picked; `.system` follows the Mac's preferred language.
    static var choice: Choice {
        Choice(rawValue: UserDefaults.standard.string(forKey: defaultsKey) ?? "") ?? .system
    }

    /// True when sentences are to be shown in Chinese. Tests set this directly.
    nonisolated(unsafe) static var chinese: Bool = {
        if let forced = ProcessInfo.processInfo.environment["PM_LANG"] { return forced.hasPrefix("zh") }
        switch choice {
        case .en: return false
        case .zhHans: return true
        case .system:
            // Simplified is the only Chinese offered: closer to a reader of Traditional
            // than English is
            return (Locale.preferredLanguages.first ?? "").hasPrefix("zh")
        }
    }()

    /// English key → Chinese template, and the stored-value templates for `Ldyn`.
    nonisolated(unsafe) static var table: [String: String] = load().strings
    nonisolated(unsafe) static var dynamic: [(regex: NSRegularExpression, zh: String)] = compile(load().dynamic)

    struct File: Decodable { var strings: [String: String]; var dynamic: [String: String]? }

    static func load(_ url: URL? = nil) -> (strings: [String: String], dynamic: [String: String]) {
        let candidates = [url,
                          Bundle.main.url(forResource: "zh-Hans", withExtension: "json"),
                          ProcessInfo.processInfo.environment["PM_ZH"].map { URL(fileURLWithPath: $0) }]
        for case let u? in candidates {
            if let d = try? Data(contentsOf: u), let f = try? JSONDecoder().decode(File.self, from: d) {
                return (f.strings, f.dynamic ?? [:])
            }
        }
        return ([:], [:])
    }

    /// "kept: {0}×{1}, {2} KB — most pixels in this group" → a regex matching the
    /// stored English, whose captures fill the Chinese template.
    static func compile(_ d: [String: String]) -> [(regex: NSRegularExpression, zh: String)] {
        // longest first: a specific template wins over a general one
        d.keys.sorted { $0.count > $1.count }.compactMap { k in
            var pattern = "^"
            var rest = Substring(k)
            while let r = rest.range(of: #"\{\d+\}"#, options: .regularExpression) {
                pattern += NSRegularExpression.escapedPattern(for: String(rest[..<r.lowerBound]))
                pattern += "(.*?)"
                rest = rest[r.upperBound...]
            }
            pattern += NSRegularExpression.escapedPattern(for: String(rest)) + "$"
            guard let re = try? NSRegularExpression(pattern: pattern, options: [.dotMatchesLineSeparators]) else { return nil }
            return (re, d[k]!)
        }
    }

    /// Put `args` into a template: `{i}` becomes args[i].
    /// One pass: a value that itself contains "{0}" — a file named so — is put in as
    /// it is, never filled in again (second review, 10).
    static func fill(_ template: String, _ args: [String]) -> String {
        guard template.contains("{") else { return template }
        var out = "", i = template.startIndex
        while i < template.endIndex {
            if template[i] == "{", let close = template[i...].firstIndex(of: "}"),
               let n = Int(template[template.index(after: i)..<close]), n >= 0, n < args.count {
                out += args[n]; i = template.index(after: close)
            } else {
                out.append(template[i]); i = template.index(after: i)
            }
        }
        return out
    }

    /// Remember a choice; it takes effect at the next launch.
    static func set(_ c: Choice) {
        if c == .system { UserDefaults.standard.removeObject(forKey: defaultsKey) }
        else { UserDefaults.standard.set(c.rawValue, forKey: defaultsKey) }
    }

    /// Whether a choice would show the other language from the one on screen now.
    static func changes(_ c: Choice) -> Bool {
        switch c {
        case .en: return chinese
        case .zhHans: return !chinese
        case .system: return (Locale.preferredLanguages.first ?? "").hasPrefix("zh") != chinese
        }
    }
}

/// A sentence to translate: the literal parts, and the values put between them.
struct LString: ExpressibleByStringInterpolation {
    var key = ""
    var args: [String] = []

    init(stringLiteral value: String) { key = value }

    init(stringInterpolation s: Interpolation) { key = s.key; args = s.args }

    struct Interpolation: StringInterpolationProtocol {
        var key = ""
        var args: [String] = []
        init(literalCapacity: Int, interpolationCount: Int) { key.reserveCapacity(literalCapacity) }
        mutating func appendLiteral(_ literal: String) { key += literal }
        mutating func appendInterpolation<T>(_ value: T) {
            key += "{\(args.count)}"
            args.append(String(describing: value))
        }
    }

    /// The English, as it was before wrapping.
    var english: String { Lang.fill(key, args) }
}

/// The sentence in the language chosen.
func L(_ s: LString) -> String {
    guard Lang.chinese, let zh = Lang.table[s.key] else { return s.english }
    return Lang.fill(zh, s.args)
}

/// For `String(format:)` sentences: the format itself is the key.
func Lf(_ format: String, _ args: CVarArg...) -> String {
    let f = Lang.chinese ? (Lang.table[format] ?? format) : format
    return String(format: f, arguments: args)
}

/// A value the catalog stores in English — where a date came from, why a copy was
/// kept — shown in the language chosen. Unknown values are shown as they are.
func Ldyn(_ s: String) -> String {
    guard Lang.chinese else { return s }
    if let zh = Lang.table[s] { return zh }
    let ns = s as NSString
    for (re, zh) in Lang.dynamic {
        if let m = re.firstMatch(in: s, range: NSRange(location: 0, length: ns.length)) {
            let caps = (1..<m.numberOfRanges).map { ns.substring(with: m.range(at: $0)) }
            // a captured piece may itself be a known value ("exif · tag")
            return Lang.fill(zh, caps.map { Lang.table[$0] ?? $0 })
        }
    }
    return s
}
