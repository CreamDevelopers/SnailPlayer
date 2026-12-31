import Foundation

public struct LoopPoints: Equatable, Hashable, Codable, Sendable {
    public var start: Double
    /// 0: the end of the song.
    public var end: Double
    public var crossfade: Double
    public var name: String

    public init(start: Double, end: Double, crossfade: Double = 0, name: String = "") {
        self.start = start
        self.end = end
        self.crossfade = crossfade
        self.name = name
    }
}

/// The parts of a .kt3 / .kt4 file (https://github.com/KEITO00/kt3-format, SPEC.md). Only the header, the meta data and
/// the lyrics are read here; audio, video and picture are places in the file.
public struct Kt3File {
    public private(set) var isVideo = false
    public private(set) var version = 0
    public private(set) var title = ""
    public private(set) var artist = ""
    public private(set) var album = ""
    public private(set) var lyrics = Lyrics()
    public private(set) var timing = Timing()
    public private(set) var loops: [LoopPoints] = []
    public private(set) var gain: Float = 1
    public private(set) var vocalGain: Float = 1
    public private(set) var accompanimentGain: Float = 1
    public private(set) var media: Range<Int>?
    public private(set) var audio: Range<Int>?
    public private(set) var vocal: Range<Int>?
    public private(set) var accompaniment: Range<Int>?
    public private(set) var picture: Range<Int>?

    public static func looksLikeOne(_ data: NSData) -> Bool {
        let b = Bytes(data)
        return b.text(0, 3) == "KT3" || b.text(0, 3) == "KT4"
    }

    /// Where the song's sound is: its own section (KT4 since version 7) or the media itself.
    public var mainAudio: Range<Int>? { isVideo && version >= 7 ? audio : media }

    /// Versions 5 to 7: every frame needs only the key frame before it, not the frames between.
    public var framesStandAlone: Bool { isVideo && (5...7).contains(version) }

    public init?(_ data: NSData) {
        let b = Bytes(data)
        guard Kt3File.looksLikeOne(data), b.count >= 48,
              let metaLen: UInt32 = b.little(24), let lyricsLen: UInt32 = b.little(28), let mediaLen: UInt32 = b.little(32),
              let fade: UInt16 = b.little(36), let sparkLen: UInt32 = b.little(38), let cacheLen: UInt32 = b.little(42),
              let start: UInt64 = b.little(8), let end: UInt64 = b.little(16), let ver: UInt8 = b.little(4)
        else { return nil }
        let sections = [metaLen, lyricsLen, mediaLen, sparkLen, cacheLen].map(Int.init)
        guard 48 + sections.reduce(0, +) <= b.count, let metaBytes = b.slice(48, sections[0]) else { return nil }
        isVideo = b.text(2, 1) == "4"
        version = Int(ver)

        let meta = (try? JSONSerialization.jsonObject(with: metaBytes.copy)) as? [String: Any] ?? [:]
        func number(_ o: [String: Any], _ k: String, _ otherwise: Double = 0) -> Double {
            guard let v = (o[k] as? NSNumber)?.doubleValue, v.isFinite else { return otherwise }
            return v
        }
        func size(_ o: [String: Any], _ k: String) -> Int { Int(max(0, min(number(o, k), 1e12))) }
        title = meta["title"] as? String ?? ""
        artist = meta["artist"] as? String ?? ""
        album = meta["album"] as? String ?? ""
        gain = Float(max(0, min(number(meta, "gain", 1), 8)))

        // Lyrics, and their second line.
        var p = 48 + sections[0]
        let lyricsEnd = p + sections[1]
        var lines: [Lyrics.Line] = []
        if sections[1] >= 4, let count: UInt32 = b.little(p) {
            p += 4
            for _ in 0..<count {
                guard p + 6 <= lyricsEnd, let bits: UInt32 = b.little(p), let n: UInt16 = b.little(p + 4), p + 6 + Int(n) <= lyricsEnd,
                      let text = b.text(p + 6, Int(n)) else { break }
                let t = Double(Float(bitPattern: bits))
                if t.isFinite { lines.append(.init(time: t, text: text)) }
                p += 6 + Int(n)
            }
        }
        let second = (meta["lyrics2"] as? [[String: Any]] ?? []).map { Lyrics.Line(time: number($0, "time"), text: $0["text"] as? String ?? "") }
        lyrics = Lyrics(lines: lines, second: second, synced: true)

        p = lyricsEnd
        if sections[2] > 0 { media = p..<p + sections[2] }
        p += sections[2]
        var sparks: [Double] = []
        for i in 0..<sections[3] / 4 {
            if let bits: UInt32 = b.little(p + i * 4) { sparks.append(Double(Float(bitPattern: bits))) }
        }
        p += sections[3] + sections[4]

        // From the end of the file: picture, accompaniment, vocals, audio.
        var tail = b.count
        func fromEnd(_ n: Int) -> Range<Int>? {
            guard n > 0, n <= tail - p else { return nil }
            tail -= n
            return tail..<tail + n
        }
        picture = fromEnd(size(meta, "thumbnailLen"))
        if let s = meta["stems"] as? [String: Any] {
            accompaniment = fromEnd(size(s, "instLen"))
            vocal = fromEnd(size(s, "vocalLen"))
            vocalGain = Float(max(0, min(number(s, "vocalGain", 1), 8)))
            accompanimentGain = Float(max(0, min(number(s, "instGain", 1), 8)))
        }
        if isVideo && version >= 7 { audio = fromEnd(size(meta, "audioLen")) }

        for l in (meta["loops"] as? [[String: Any]] ?? []).prefix(10) {
            let (from, to) = (max(0, number(l, "start")), max(0, number(l, "end")))
            if to > 0 && to <= from { continue }
            loops.append(.init(start: from, end: to, crossfade: max(0, min(number(l, "crossfadeMs"), 10000)) / 1000, name: String((l["name"] as? String ?? "").prefix(24))))
        }
        let (hs, he) = (Double(bitPattern: start), Double(bitPattern: end))
        if loops.isEmpty, hs.isFinite, he.isFinite, hs > 0 || he > hs {
            loops = [.init(start: max(0, hs), end: he > hs ? he : 0, crossfade: Double(fade) / 1000)]
        }

        timing = Timing(
            bpm: number(meta, "bpm"), offset: number(meta, "bpmOffset"), beats: max(1, Int(max(0, min(number(meta, "bpmBeats", 4), 64)))),
            downbeat: Int(max(0, min(number(meta, "bpmDownbeat"), 64))),
            chorus: (meta["chorusSections"] as? [[String: Any]] ?? []).compactMap {
                let (a, z) = (number($0, "start"), number($0, "end"))
                return z > a ? a...z : nil
            },
            sparks: sparks.filter(\.isFinite).sorted())
    }
}

/// The song's beat.
public struct Timing: Equatable, Sendable {
    public var bpm = 0.0, offset = 0.0
    public var beats = 4, downbeat = 0
    public var chorus: [ClosedRange<Double>] = []
    public var sparks: [Double] = []

    public init() {}
    public init(bpm: Double, offset: Double, beats: Int, downbeat: Int, chorus: [ClosedRange<Double>], sparks: [Double]) {
        self.bpm = (20...1000).contains(bpm) ? bpm : 0
        self.offset = offset
        self.beats = beats
        self.downbeat = downbeat
        self.chorus = chorus
        self.sparks = sparks
    }

    /// How hard the beat hits now, 1 on it and fading; nil without a tempo.
    public func pulse(at t: Double) -> Double? {
        guard bpm > 0 else { return nil }
        let b = (t - offset) * bpm / 60
        let i = b.rounded(.down)
        let bar = Int(i.truncatingRemainder(dividingBy: Double(beats)) + Double(beats)) % beats
        return pow(1 - (b - i), 3) * (bar == downbeat % beats ? 1 : 0.6)
    }

    public func inChorus(_ t: Double) -> Bool { chorus.contains { $0.contains(t) } }

    /// Whether a spark is due after `a`, up to `b`.
    public func spark(after a: Double, upTo b: Double) -> Bool { sparks.contains { $0 > a && $0 <= b } }
}
