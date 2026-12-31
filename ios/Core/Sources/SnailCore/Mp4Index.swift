import Foundation

/// The video track of an MP4: where each picture is in the file and when it is shown.
public struct Mp4Index {
    public struct Sample: Equatable, Sendable {
        public var offset: Int, size: Int
        /// Seconds.
        public var time: Double, duration: Double
        public var isKey: Bool
    }

    /// Four letters: vp09, avc1, hvc1 ...
    public private(set) var codec = ""
    public private(set) var width = 0, height = 0
    /// In the order of decoding.
    public private(set) var samples: [Sample] = []
    /// The decoder's settings (the body of avcC, hvcC or vpcC).
    public private(set) var config = Data()
    public private(set) var duration = 0.0
    /// Quarter turns clockwise that the picture needs.
    public private(set) var turns = 0
    /// Places of the key frames in `samples`.
    public private(set) var keys: [Int] = []

    /// `range`: where the MP4 is in the file. Offsets of the samples count from the start of the file.
    public init?(_ data: NSData, _ range: Range<Int>) {
        let file = Bytes(data, range)
        guard let moov = Self.child(file, "moov") else { return nil }
        let movieScale = Self.child(moov, "mvhd").flatMap { m -> Double? in
            let v: UInt32? = m.little(0, as: UInt8.self) == 1 ? m.big(20) : m.big(12)
            return v.map(Double.init)
        } ?? 1000
        for (type, trak) in Self.boxes(moov) where type == "trak" {
            if read(trak, file, movieScale) { return }
        }
        return nil
    }

    private static func boxes(_ b: Bytes) -> [(String, Bytes)] {
        var out: [(String, Bytes)] = []
        var p = 0
        while let n: UInt32 = b.big(p), let type = b.text(p + 4, 4) {
            var (size, head) = (Int(n), 8)
            if size == 1 {
                guard let long: UInt64 = b.big(p + 8), long <= UInt64(Int.max) else { break }
                (size, head) = (Int(long), 16)
            } else if size == 0 { size = b.count - p }
            guard size >= head, let body = b.slice(p + head, size - head) else { break }
            out.append((type, body))
            p += size
        }
        return out
    }

    private static func child(_ b: Bytes, _ type: String) -> Bytes? { boxes(b).first { $0.0 == type }?.1 }

    private static func path(_ b: Bytes, _ types: String...) -> Bytes? {
        var at: Bytes? = b
        for t in types { at = at.flatMap { child($0, t) } }
        return at
    }

    /// A table: a count at `at`, then rows of `row` bytes; never more rows than there are bytes.
    private static func rows(_ b: Bytes?, _ at: Int = 4, row: Int) -> Int {
        guard let b, let n: UInt32 = b.big(at) else { return 0 }
        return min(Int(n), max(0, b.count - at - 4) / row)
    }

    private mutating func read(_ trak: Bytes, _ file: Bytes, _ movieScale: Double) -> Bool {
        guard Self.path(trak, "mdia", "hdlr")?.text(8, 4) == "vide", let mdhd = Self.path(trak, "mdia", "mdhd"),
              let stbl = Self.path(trak, "mdia", "minf", "stbl"),
              let scale: UInt32 = mdhd.little(0, as: UInt8.self) == 1 ? mdhd.big(20) : mdhd.big(12), scale > 0,
              let entry = Self.child(stbl, "stsd").flatMap({ $0.slice(8, $0.count - 8) }).flatMap({ Self.boxes($0).first }),
              let w: UInt16 = entry.1.big(24), let h: UInt16 = entry.1.big(26), w > 0, h > 0
        else { return false }
        codec = entry.0
        width = Int(w)
        height = Int(h)
        if entry.1.count > 78, let extra = entry.1.slice(78, entry.1.count - 78) {
            for name in ["avcC", "hvcC", "vpcC"] { if let c = Self.child(extra, name) { config = c.copy } }
        }
        if let t = Self.child(trak, "tkhd") {
            let m = t.little(0, as: UInt8.self) == 1 ? 52 : 40
            if let a: Int32 = t.big(m), let b: Int32 = t.big(m + 4) {
                turns = a > 0 ? 0 : a < 0 ? 2 : b > 0 ? 1 : b < 0 ? 3 : 0
            }
        }

        let sizes = Self.child(stbl, "stsz")
        guard let fixed: UInt32 = sizes?.big(4), let countField: UInt32 = sizes?.big(8) else { return false }
        let count = fixed > 0 ? min(Int(countField), file.count) : Self.rows(sizes, 8, row: 4)
        guard count > 0 else { return false }

        // Where: chunks, and how many samples each holds.
        let co32 = Self.child(stbl, "stco"), co64 = Self.child(stbl, "co64"), stsc = Self.child(stbl, "stsc")
        let chunks = co32 != nil ? Self.rows(co32, row: 4) : Self.rows(co64, row: 8)
        let runs = Self.rows(stsc, row: 12)
        guard chunks > 0, runs > 0 else { return false }
        samples.reserveCapacity(count)
        var run = 0, n = 0
        for c in 0..<chunks {
            while run + 1 < runs, let first: UInt32 = stsc!.big(8 + (run + 1) * 12), Int(first) <= c + 1 { run += 1 }
            let per = Int(stsc!.big(12 + run * 12, as: UInt32.self) ?? 0)
            var at = co32 != nil ? Int(co32!.big(8 + c * 4, as: UInt32.self) ?? 0) : Int(clamping: co64!.big(8 + c * 8, as: UInt64.self) ?? 0)
            for _ in 0..<per where n < count {
                let size = fixed > 0 ? Int(fixed) : Int(sizes!.big(12 + n * 4, as: UInt32.self) ?? 0)
                guard at <= file.count, size <= file.count - at else { break }
                samples.append(.init(offset: file.range.lowerBound + at, size: size, time: 0, duration: 0, isKey: false))
                at += size
                n += 1
            }
            if n >= count { break }
        }
        guard !samples.isEmpty else { return false }

        // When: decoding times, plus the shift to showing times, minus what the edit list cuts off the front.
        let stts = Self.child(stbl, "stts"), ctts = Self.child(stbl, "ctts"), stss = Self.child(stbl, "stss")
        var start: Int64 = 0, empty = 0.0
        if let elst = Self.path(trak, "edts", "elst") {
            let v1 = elst.little(0, as: UInt8.self) == 1
            for i in 0..<Self.rows(elst, row: v1 ? 20 : 12) {
                let p = 8 + i * (v1 ? 20 : 12)
                let media: Int64 = v1 ? elst.big(p + 8) ?? 0 : Int64(elst.big(p + 4, as: Int32.self) ?? 0)
                if media >= 0 {
                    start = media
                    break
                }
                empty += Double(v1 ? elst.big(p, as: UInt64.self) ?? 0 : UInt64(elst.big(p, as: UInt32.self) ?? 0)) / max(1, movieScale)
            }
        }
        var i = 0, t: Int64 = 0, last: Int64 = 0
        for r in 0..<Self.rows(stts, row: 8) {
            let many = Int(stts!.big(8 + r * 8, as: UInt32.self) ?? 0)
            last = Int64(stts!.big(12 + r * 8, as: UInt32.self) ?? 0)
            for _ in 0..<many where i < samples.count {
                samples[i].time = Double(t)
                samples[i].duration = Double(last) / Double(scale)
                t &+= last
                i += 1
            }
            if i >= samples.count { break }
        }
        while i < samples.count {  // a table too short: at the same pace
            samples[i].time = Double(t)
            samples[i].duration = Double(last) / Double(scale)
            t &+= max(1, last)
            i += 1
        }
        i = 0
        for r in 0..<Self.rows(ctts, row: 8) {
            let many = Int(ctts!.big(8 + r * 8, as: UInt32.self) ?? 0)
            let shift = Double(ctts!.big(12 + r * 8, as: Int32.self) ?? 0)
            for _ in 0..<many where i < samples.count {
                samples[i].time += shift
                i += 1
            }
            if i >= samples.count { break }
        }
        for i in samples.indices { samples[i].time = (samples[i].time - Double(start)) / Double(scale) + empty }

        if let stss {
            for r in 0..<Self.rows(stss, row: 4) {
                if let k: UInt32 = stss.big(8 + r * 4), k >= 1, Int(k) <= samples.count { samples[Int(k) - 1].isKey = true }
            }
            samples[0].isKey = true
        } else {
            for i in samples.indices { samples[i].isKey = true }
        }
        keys = samples.indices.filter { samples[$0].isKey }
        duration = samples.map { $0.time + $0.duration }.max() ?? 0
        return true
    }

    /// The key frame from which the picture at `t` can be decoded.
    public func key(for t: Double) -> Int {
        var (lo, hi) = (0, keys.count)
        while lo < hi {
            let m = (lo + hi) / 2
            if samples[keys[m]].time <= t + 0.002 { lo = m + 1 } else { hi = m }
        }
        return lo > 0 ? keys[lo - 1] : keys.first ?? 0
    }

    /// The last sample at or after `key` shown at or before `t`, up to the next key frame.
    public func sample(for t: Double, from key: Int) -> Int {
        var best = key
        var i = key
        while i < samples.count, i == key || !samples[i].isKey {
            if samples[i].time <= t + 0.002, samples[i].time >= samples[best].time { best = i }
            i += 1
        }
        return best
    }
}
