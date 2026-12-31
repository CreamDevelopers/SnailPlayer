import Foundation

public struct Lyrics: Equatable, Sendable {
    public struct Line: Equatable, Sendable {
        public var time: Double
        public var text: String
        public init(time: Double, text: String) {
            self.time = time
            self.text = text
        }
    }

    public private(set) var lines: [Line] = []
    public private(set) var second: [Line] = []
    public private(set) var isSynced = false
    public var isEmpty: Bool { lines.allSatisfy { $0.text.isEmpty } }

    public init() {}

    public init(lines: [Line], second: [Line] = [], synced: Bool) {
        // Sorted by time; lines of the same time stay in their order.
        func ordered(_ l: [Line]) -> [Line] {
            l.filter { $0.time.isFinite }
                .map { Line(time: $0.time, text: $0.text.trimmingCharacters(in: .whitespacesAndNewlines)) }
                .enumerated().sorted { ($0.element.time, $0.offset) < ($1.element.time, $1.offset) }.map(\.element)
        }
        self.lines = synced ? ordered(lines) : lines
        self.second = ordered(second)
        isSynced = synced && !lines.isEmpty
    }

    /// The line being sung; nil before the first one.
    public func index(at t: Double) -> Int? { isSynced ? Lyrics.last(lines, t) : nil }

    /// The translation (or whatever the second line holds) for now.
    public func secondText(at t: Double) -> String? {
        guard let i = Lyrics.last(second, t), !second[i].text.isEmpty else { return nil }
        return second[i].text
    }

    private static func last(_ l: [Line], _ t: Double) -> Int? {
        var (lo, hi) = (0, l.count)
        while lo < hi {
            let m = (lo + hi) / 2
            if l[m].time <= t { lo = m + 1 } else { hi = m }
        }
        return lo > 0 ? lo - 1 : nil
    }

    /// LRC, or plain text when there is no time in it.
    public init(lrc text: String) {
        var timed: [Line] = [], plain: [Line] = [], second: [Line] = []
        var offset = 0.0
        for raw in text.replacingOccurrences(of: "\r\n", with: "\n").replacingOccurrences(of: "\r", with: "\n").split(separator: "\n", omittingEmptySubsequences: false) {
            var rest = raw.trimmingCharacters(in: .whitespaces)[...]
            if rest.first == "\u{FEFF}" { rest = rest.dropFirst() }
            var times: [Double] = []
            var isTag = false
            while rest.first == "[", let close = rest.firstIndex(of: "]") {
                let inside = rest[rest.index(after: rest.startIndex)..<close]
                if let t = Lyrics.time(inside) {
                    times.append(t)
                } else if times.isEmpty, let colon = inside.firstIndex(of: ":"), inside[..<colon].allSatisfy({ $0.isLetter || $0 == "#" }) {
                    if inside[..<colon].lowercased() == "offset", let ms = Double(inside[inside.index(after: colon)...].trimmingCharacters(in: .whitespaces)) {
                        offset = ms / 1000
                    }
                    isTag = true
                } else { break }
                rest = rest[rest.index(after: close)...]
            }
            let words = Lyrics.withoutWordTimes(rest).trimmingCharacters(in: .whitespaces)
            for t in times { timed.append(.init(time: t, text: words)) }
            if times.isEmpty && !isTag { plain.append(.init(time: 0, text: words)) }
        }
        guard !timed.isEmpty else {
            while plain.last?.text.isEmpty == true { plain.removeLast() }
            self.init(lines: plain, synced: false)
            return
        }
        // Two lines at one time: the second is the translation.
        var first: [Line] = []
        for l in Lyrics(lines: timed, synced: true).lines {
            let line = Line(time: max(0, l.time - offset), text: l.text)
            if let f = first.last, f.time == line.time, !f.text.isEmpty { second.append(line) } else { first.append(line) }
        }
        // A translation ends with its line.
        if !second.isEmpty {
            let having = Set(second.map(\.time))
            second += first.filter { !having.contains($0.time) }.map { Line(time: $0.time, text: "") }
        }
        self.init(lines: first, second: second, synced: true)
    }

    private static func time(_ s: Substring) -> Double? {
        let parts = s.split(separator: ":", omittingEmptySubsequences: false)
        guard parts.count == 2 || parts.count == 3, parts.allSatisfy({ !$0.isEmpty && $0.allSatisfy { $0.isASCII && ($0.isNumber || $0 == ".") } }) else { return nil }
        var t = 0.0
        for p in parts {
            guard let v = Double(p) else { return nil }
            t = t * 60 + v
        }
        return t
    }

    /// "<00:12.34>word" of enhanced LRC.
    private static func withoutWordTimes(_ s: Substring) -> String {
        var out = ""
        var rest = s
        while let open = rest.firstIndex(of: "<") {
            guard let close = rest[open...].firstIndex(of: ">"), time(rest[rest.index(after: open)..<close]) != nil else {
                out += rest[...open]
                rest = rest[rest.index(after: open)...]
                continue
            }
            out += rest[..<open]
            rest = rest[rest.index(after: close)...]
        }
        return out + rest
    }
}
