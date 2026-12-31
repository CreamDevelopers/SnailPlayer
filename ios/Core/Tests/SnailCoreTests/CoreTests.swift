import CSnail
import XCTest
@testable import SnailCore

/// Every sample tells its own frame number, so any slip shows.
final class Ramp: PCMSource {
    let sampleRate = 1000.0
    let channels = 2
    let length: Int64
    let real: Int64
    var at: Int64 = 0
    init(_ length: Int64, real: Int64? = nil) {
        self.length = length
        self.real = real ?? length
    }
    func seek(_ frame: Int64) throws { at = frame }
    func read(_ out: UnsafeMutablePointer<Float>, _ frames: Int) throws -> Int {
        let n = Int(max(0, min(Int64(min(frames, 37)), real - at)))
        for i in 0..<n {
            out[i * 2] = Float(at + Int64(i))
            out[i * 2 + 1] = 1
        }
        at += Int64(n)
        return n
    }
}

final class LoopTests: XCTestCase {
    private func take(_ r: LoopingReader, _ frames: Int) throws -> (left: [Float], right: [Float], starts: [Int64]) {
        var l: [Float] = [], rr: [Float] = [], starts: [Int64] = []
        var buf = [Float](repeating: 0, count: 200)
        while l.count < frames {
            let (n, s) = try buf.withUnsafeMutableBufferPointer { try r.read($0.baseAddress!, min(100, frames - l.count)) }
            if n == 0 { break }
            starts.append(s)
            for i in 0..<n {
                l.append(buf[i * 2])
                rr.append(buf[i * 2 + 1])
            }
        }
        return (l, rr, starts)
    }

    func testStraightToTheEnd() throws {
        let r = LoopingReader(Ramp(500))
        XCTAssertEqual(try take(r, 1000).left, (0..<500).map(Float.init))
        XCTAssertEqual(r.rounds, 0)
        try r.seek(490)
        XCTAssertEqual(try take(r, 1000).left, (490..<500).map(Float.init))
    }

    func testLoopHasNoGap() throws {
        let r = LoopingReader(Ramp(1000))
        try r.setLoop(.init(start: 0.2, end: 0.6), at: 0)
        let got = try take(r, 1400).left
        XCTAssertEqual(got, (Array(0..<600) + Array(200..<600) + Array(200..<600)).map(Float.init))
        XCTAssertEqual(r.rounds, 2)
    }

    func testStretchesSayWhereTheyBegin() throws {
        let r = LoopingReader(Ramp(1000))
        try r.setLoop(.init(start: 0.2, end: 0.6), at: 550)
        var buf = [Float](repeating: 0, count: 2000)
        for _ in 0..<40 {
            let (n, s) = try buf.withUnsafeMutableBufferPointer { try r.read($0.baseAddress!, 1000) }
            for i in 0..<n { XCTAssertEqual(buf[i * 2], Float(s) + Float(i)) }
        }
    }

    func testCrossfadeKeepsTheLevelAndTheLength() throws {
        let r = LoopingReader(Ramp(1000))
        try r.setLoop(.init(start: 0.3, end: 0.7, crossfade: 0.1), at: 500)
        let got = try take(r, 700)
        XCTAssertEqual(Array(got.left[0..<100]), (500..<600).map(Float.init))
        // From the end of the loop into its start: 400 frames later it has gone round exactly once.
        XCTAssertEqual(Array(got.left[200..<500]), (300..<600).map(Float.init))
        for v in got.right { XCTAssert(v >= 0.99 && v <= 1.42) }
        XCTAssertEqual(got.left[199], 299.5, accuracy: 6)
    }

    func testBeyondTheLoopGoesToItsStart() throws {
        let r = LoopingReader(Ramp(1000))
        try r.setLoop(.init(start: 0.1, end: 0.5), at: 800)
        XCTAssertEqual(try take(r, 3).left, [100, 101, 102])
        try r.setLoop(nil, at: 800)
        XCTAssertEqual(try take(r, 3).left, [800, 801, 802])
    }

    func testFileShorterThanItSays() throws {
        let r = LoopingReader(Ramp(1000, real: 700))
        try r.setLoop(.init(start: 0.6, end: 0), at: 600)
        XCTAssertEqual(try take(r, 250).left, (Array(600..<700) + Array(600..<700) + Array(600..<650)).map(Float.init))
    }

    func testAnImpossibleLoopIsNone() throws {
        let r = LoopingReader(Ramp(100))
        try r.setLoop(.init(start: 0.05, end: 0.05), at: 0)
        XCTAssertNil(r.loop)
        XCTAssertEqual(try take(r, 1000).left.count, 100)
    }
}

final class RingTests: XCTestCase {
    private func block(_ n: Int, _ v: Float) -> [Float] { (0..<n).flatMap { _ in [v, v, Float(0), Float(0)] } }

    func testPlaysPausesAndFlushes() {
        let r = snail_ring_new(4096)!
        defer { snail_ring_free(r) }
        var l = [Float](repeating: 9, count: 512), rr = l
        XCTAssertEqual(snail_ring_render(r, &l, &rr, 512), 0)
        XCTAssertEqual(l, [Float](repeating: 0, count: 512))
        snail_ring_write(r, block(4096, 0.5), 4096)
        XCTAssertEqual(snail_ring_space(r), 0)
        XCTAssertEqual(snail_ring_render(r, &l, &rr, 512), 0)  // stopped: nothing moves
        snail_ring_play(r, true)
        XCTAssertEqual(snail_ring_render(r, &l, &rr, 512), 512)
        XCTAssertLessThan(l[0], 0.01)
        XCTAssertEqual(l[511], 0.5, accuracy: 1e-4)
        snail_ring_play(r, false)
        let faded = snail_ring_render(r, &l, &rr, 512)
        XCTAssert((255...257).contains(faded))
        XCTAssertEqual(l[511], 0)
        for i in 1..<512 { XCTAssertLessThan(abs(l[i] - l[i - 1]), 0.01) }

        snail_ring_flush(r)
        XCTAssertEqual(snail_ring_space(r), 4096)
        var f: UInt64 = 0, t = 0.0
        snail_ring_position(r, &f, &t)
        XCTAssertEqual(f, 4096)
    }

    func testAFlushMakesNoClick() {
        let r = snail_ring_new(4096)!
        defer { snail_ring_free(r) }
        var l = [Float](repeating: 0, count: 512), rr = l
        snail_ring_play(r, true)
        snail_ring_write(r, block(2000, 0.8), 2000)
        _ = snail_ring_render(r, &l, &rr, 512)
        let last = l[511]
        snail_ring_flush(r)
        snail_ring_write(r, block(1000, -0.8), 1000)
        XCTAssertEqual(snail_ring_render(r, &l, &rr, 512), 512)
        XCTAssertLessThan(abs(l[0] - last), 0.02)
        for i in 1..<512 { XCTAssertLessThan(abs(l[i] - l[i - 1]), 0.02) }
        XCTAssertEqual(l[511], -0.8, accuracy: 1e-3)
    }

    func testRunningDryAndComingBack() {
        let r = snail_ring_new(1024)!
        defer { snail_ring_free(r) }
        var l = [Float](repeating: 0, count: 512), rr = l
        snail_ring_play(r, true)
        snail_ring_write(r, block(700, 0.5), 700)
        _ = snail_ring_render(r, &l, &rr, 512)
        XCTAssertEqual(snail_ring_render(r, &l, &rr, 512), 188)
        for i in 1..<512 { XCTAssertLessThan(abs(l[i] - l[i - 1]), 0.02) }
        XCTAssertEqual(l[511], 0)
        XCTAssertEqual(snail_ring_space(r), 1024)
    }

    func testPartsAreMixedByTheirVolumes() {
        let r = snail_ring_new(48000)!
        defer { snail_ring_free(r) }
        var l = [Float](repeating: 0, count: 40000), rr = l
        snail_ring_play(r, true)
        snail_ring_gains(r, 0, 1)
        snail_ring_write(r, (0..<40000).flatMap { _ in [Float(0.5), 0.5, 0.25, 0.1] }, 40000)
        _ = snail_ring_render(r, &l, &rr, 40000)
        XCTAssertEqual(l[39999], 0.25, accuracy: 1e-3)
        XCTAssertEqual(rr[39999], 0.1, accuracy: 1e-3)
    }

    /// One thread writes, one reads, a third seeks: every value read must be one that was written, in order.
    func testTwoThreads() {
        let r = snail_ring_new(2048)!
        snail_ring_play(r, true)
        let total = 400_000
        let writer = expectation(description: "written")
        DispatchQueue.global().async {
            var next = 0
            while next < total {
                let n = min(Int(snail_ring_space(r)), 300, total - next)
                if n == 0 {
                    usleep(50)
                    continue
                }
                snail_ring_write(r, (0..<n).flatMap { [Float(next + $0), 0, 0, 0] }, UInt32(n))
                next += n
            }
            writer.fulfill()
        }
        var l = [Float](repeating: 0, count: 128), rr = l
        var read = 0, first = true
        let until = Date().addingTimeInterval(20)
        while read < total && Date() < until {
            let n = Int(snail_ring_render(r, &l, &rr, 128))
            // Past the fade-in, and where nothing ran dry, the samples are the numbers written.
            if !first && n == 128 && l[127] > 0 && l[0] == Float(read) { for i in 0..<128 { XCTAssertEqual(l[i], Float(read + i)) } }
            read += n
            first = false
        }
        wait(for: [writer], timeout: 5)
        XCTAssertEqual(read, total)
        snail_ring_free(r)
    }
}

final class QueueTests: XCTestCase {
    private func queue(_ s: String, _ at: Int = 0) -> PlayQueue {
        var q = PlayQueue()
        q.set(s.map(String.init), startAt: at)
        return q
    }
    private func names(_ q: PlayQueue) -> String { q.items.map(\.track).joined() }

    func testEndAndRepeat() {
        var q = queue("abc", 1)
        XCTAssertEqual(q.advance(auto: true)?.track, "c")
        XCTAssertNil(q.advance(auto: true))
        XCTAssertEqual(q.current?.track, "c")
        q.repeatMode = .all
        XCTAssertEqual(q.advance(auto: true)?.track, "a")
        q.repeatMode = .one
        XCTAssertEqual(q.advance(auto: true)?.track, "a")
        XCTAssertEqual(q.advance(auto: false)?.track, "b")
        XCTAssertEqual(q.back()?.track, "a")
        XCTAssertEqual(q.back()?.track, "c")
    }

    func testEditingKeepsTheCurrentSong() {
        var q = queue("abcde", 2)
        q.move(from: [0], to: 5)
        XCTAssertEqual(names(q), "bcdea")
        XCTAssertEqual(q.current?.track, "c")
        q.move(from: [1], to: 0)
        XCTAssertEqual(names(q), "cbdea")
        XCTAssertEqual(q.index, 0)
        q.playNext(["x", "y"])
        XCTAssertEqual(names(q), "cxybdea")
        q.remove(Set(q.items.map(\.id)))
        XCTAssertEqual(names(q), "c")
        q.append(["z"])
        q.removeTracks(["c"])
        XCTAssertEqual(q.current?.track, "z")
        q.removeTracks(["z"])
        XCTAssertNil(q.current)
        XCTAssertNil(q.advance(auto: false))
        XCTAssertNil(q.back())
    }

    func testShuffleAndBack() {
        var q = queue("abcdefghij", 4)
        q.setShuffle(true)
        XCTAssertEqual(q.current?.track, "e")
        XCTAssertEqual(q.index, 0)
        XCTAssertEqual(names(q).sorted(), "abcdefghij".sorted())
        q.advance(auto: false)
        let now = q.current?.track
        q.setShuffle(false)
        XCTAssertEqual(names(q), "abcdefghij")
        XCTAssertEqual(q.current?.track, now)
    }

    func testSaving() throws {
        var q = queue("abc", 1)
        q.setShuffle(true)
        XCTAssertEqual(try JSONDecoder().decode(PlayQueue.self, from: JSONEncoder().encode(q)), q)
    }
}

final class LyricsTests: XCTestCase {
    func testLrc() {
        let l = Lyrics(lrc: "[ti:歌]\r\n[offset:500]\n[00:10.50][01:00]くりかえし\n[00:20.00]<00:20.00>ひか<00:21.00>り\n[00:20.00]light\n[00:30]\n")
        XCTAssertTrue(l.isSynced)
        XCTAssertEqual(l.lines.map(\.text), ["くりかえし", "ひかり", "", "くりかえし"])
        XCTAssertEqual(l.lines.map(\.time), [10, 19.5, 29.5, 59.5])
        XCTAssertNil(l.index(at: 9))
        XCTAssertEqual(l.index(at: 10), 0)
        XCTAssertEqual(l.index(at: 1000), 3)
        XCTAssertEqual(l.secondText(at: 20), "light")
        XCTAssertNil(l.secondText(at: 40))
    }

    func testPlainAndOdd() {
        let l = Lyrics(lrc: "ひとつめ\n\nふたつめ [笑]\n\n")
        XCTAssertFalse(l.isSynced)
        XCTAssertEqual(l.lines.map(\.text), ["ひとつめ", "", "ふたつめ [笑]"])
        XCTAssertNil(l.index(at: 3))
        XCTAssertTrue(Lyrics(lrc: "").isEmpty)
        XCTAssertEqual(Lyrics(lrc: "[00:01]a < b\n").lines[0].text, "a < b")
    }
}

final class Kt3Tests: XCTestCase {
    static func file(_ magic: String, version: UInt8, meta: String, lyrics: [(Float, String)] = [], media: Data = Data(), sparks: [Float] = [], tail: Data = Data(),
                     loop: (Double, Double, UInt16) = (0, 0, 0)) -> Data {
        func le<T: FixedWidthInteger>(_ v: T) -> Data { withUnsafeBytes(of: v.littleEndian) { Data($0) } }
        var ly = Data()
        if !lyrics.isEmpty {
            ly += le(UInt32(lyrics.count))
            for (t, s) in lyrics { ly += le(t.bitPattern) + le(UInt16(s.utf8.count)) + Data(s.utf8) }
        }
        let m = Data(meta.utf8)
        var d = Data(magic.utf8) + Data([0, version, 0, 0, 0])
        d += le(loop.0.bitPattern) + le(loop.1.bitPattern) + le(UInt32(m.count)) + le(UInt32(ly.count)) + le(UInt32(media.count))
        d += le(loop.2) + le(UInt32(sparks.count * 4)) + le(UInt32(0)) + Data([0, 0])
        return d + m + ly + media + sparks.reduce(Data()) { $0 + le($1.bitPattern) } + tail
    }

    func testSections() throws {
        let meta = #"{"title":"夜","artist":"だれか","bpm":120,"audioLen":3,"thumbnailLen":2,"gain":0.5,"stems":{"vocalLen":4,"instLen":5,"vocalGain":0.8},"loops":[{"start":5,"end":2},{"start":1,"end":2.5,"crossfadeMs":20,"name":"サビ"}],"lyrics2":[{"time":1,"text":"one"}],"chorusSections":[{"start":2,"end":3}],"none":null}"#
        let d = Self.file("KT4", version: 8, meta: meta, lyrics: [(1, "いち"), (2, "")], media: Data("MOVIE".utf8), sparks: [1.5], tail: Data("aaavvvviiiiipp".utf8))
        let f = try XCTUnwrap(Kt3File(d as NSData))
        func at(_ r: Range<Int>?) -> String? { r.map { String(decoding: d[$0], as: UTF8.self) } }
        XCTAssertEqual(at(f.media), "MOVIE")
        XCTAssertEqual(at(f.audio), "aaa")
        XCTAssertEqual(at(f.vocal), "vvvv")
        XCTAssertEqual(at(f.accompaniment), "iiiii")
        XCTAssertEqual(at(f.picture), "pp")
        XCTAssertEqual(at(f.mainAudio), "aaa")
        XCTAssertEqual(f.title, "夜")
        XCTAssertEqual(f.gain, 0.5)
        XCTAssertEqual(f.vocalGain, 0.8)
        XCTAssertEqual(f.loops, [.init(start: 1, end: 2.5, crossfade: 0.02, name: "サビ")])
        XCTAssertEqual(f.lyrics.lines.map(\.text), ["いち", ""])
        XCTAssertEqual(f.lyrics.secondText(at: 1.2), "one")
        XCTAssertTrue(f.timing.spark(after: 1.4, upTo: 1.5))
        XCTAssertFalse(f.timing.spark(after: 1.5, upTo: 9))
        XCTAssertEqual(try XCTUnwrap(f.timing.pulse(at: 0)), 1, accuracy: 1e-9)
        XCTAssertEqual(try XCTUnwrap(f.timing.pulse(at: 0.5)), 0.6, accuracy: 1e-9)
        XCTAssertNotNil(f.timing.pulse(at: -3.3))
        XCTAssertFalse(f.framesStandAlone)
    }

    func testHeaderLoopAndBadSizes() throws {
        let f = try XCTUnwrap(Kt3File(Self.file("KT3", version: 1, meta: #"{"thumbnailLen":1e300,"audioLen":-4,"bpm":"x"}"#, media: Data([1]), loop: (3, 9, 50)) as NSData))
        XCTAssertEqual(f.loops, [.init(start: 3, end: 9, crossfade: 0.05)])
        XCTAssertNil(f.picture)
        XCTAssertNil(f.timing.pulse(at: 1))
        XCTAssertEqual(f.mainAudio, f.media)
    }

    /// Cut anywhere or with any byte changed, it may be refused but never crash or point outside the file.
    func testDamage() {
        let good = Self.file("KT4", version: 7, meta: #"{"title":"a","audioLen":3}"#, lyrics: [(1, "x")], media: Data([1, 2, 3]), sparks: [1], tail: Data([4, 5, 6]))
        func check(_ d: Data) {
            guard let f = Kt3File(d as NSData) else { return }
            for r in [f.media, f.audio, f.vocal, f.accompaniment, f.picture] { if let r { XCTAssert(r.upperBound <= d.count && r.lowerBound >= 0) } }
        }
        for n in 0..<good.count { check(good.prefix(n)) }
        for i in good.indices { for v: UInt8 in [0, 1, 0x7f, 0xff] { var d = good; d[i] = v; check(d) } }
    }
}

final class Mp4Tests: XCTestCase {
    private func be<T: FixedWidthInteger>(_ v: T) -> Data { withUnsafeBytes(of: v.bigEndian) { Data($0) } }
    private func box(_ t: String, _ b: Data) -> Data { be(UInt32(b.count + 8)) + Data(t.utf8) + b }
    private func full(_ rows: [[UInt32]]) -> Data { be(UInt32(0)) + be(UInt32(rows.count)) + rows.joined().reduce(Data()) { $0 + be($1) } }

    private func movie() -> Data {
        let ftyp = box("ftyp", Data("isom0000".utf8))
        func moov(_ at: UInt32) -> Data {
            var entry = Data(count: 78)
            entry.replaceSubrange(24..<28, with: be(UInt16(640)) + be(UInt16(360)))
            let stsd = box("stsd", be(UInt32(0)) + be(UInt32(1)) + box("vp09", entry + box("vpcC", Data([9]))))
            let stbl = box("stbl", stsd + box("stts", full([[3, 100], [2, 200]])) + box("stss", full([[1], [4]]))
                + box("stsc", full([[1, 2, 1], [2, 3, 1]])) + box("stco", full([[at], [at + 100]]))
                + box("stsz", be(UInt32(0)) + be(UInt32(0)) + be(UInt32(5)) + [10, 20, 30, 40, 50].reduce(Data()) { $0 + be(UInt32($1)) }))
            let mdia = box("mdia", box("mdhd", Data(count: 12) + be(UInt32(1000)) + Data(count: 8)) + box("hdlr", Data(count: 8) + Data("vide".utf8) + Data(count: 12)) + box("minf", stbl))
            let edts = box("edts", box("elst", full([[1000, 100, 0x10000]])))
            return box("moov", box("mvhd", Data(count: 12) + be(UInt32(1000)) + Data(count: 80)) + box("trak", edts + mdia))
        }
        let at = UInt32(ftyp.count + moov(0).count + 8)
        return ftyp + moov(at) + box("mdat", Data(count: 300))
    }

    func testTables() throws {
        let m = movie(), lead = Data(count: 13)
        let i = try XCTUnwrap(Mp4Index((lead + m) as NSData, 13..<13 + m.count))
        XCTAssertEqual(i.codec, "vp09")
        XCTAssertEqual([i.width, i.height], [640, 360])
        XCTAssertEqual(i.config, Data([9]))
        let base = i.samples[0].offset
        XCTAssertEqual(i.samples.map { $0.offset - base }, [0, 10, 100, 130, 170])
        XCTAssertEqual(base, 13 + m.count - 300)
        XCTAssertEqual(i.samples.map { ($0.time * 1000).rounded() }, [-100, 0, 100, 200, 400])
        XCTAssertEqual(i.keys, [0, 3])
        XCTAssertEqual(i.key(for: 0.15), 0)
        XCTAssertEqual(i.key(for: 0.2), 3)
        XCTAssertEqual(i.key(for: -5), 0)
        XCTAssertEqual(i.sample(for: 0.15, from: 0), 2)
        XCTAssertEqual(i.sample(for: 9, from: 3), 4)
        XCTAssertEqual(i.sample(for: -5, from: 0), 0)
    }

    func testDamage() {
        let good = movie()
        for n in stride(from: 0, to: good.count, by: 3) { _ = Mp4Index(good.prefix(n) as NSData, 0..<n) }
        for i in 0..<good.count - 300 {
            for v: UInt8 in [0, 1, 0x7f, 0xff] {
                var d = good
                d[i] = v
                if let m = Mp4Index(d as NSData, 0..<d.count) { for s in m.samples { XCTAssert(s.offset >= 0 && s.offset + s.size <= d.count) } }
            }
        }
    }
}

final class HillTests: XCTestCase {
    func testShape() {
        var h = HillBuilder(points: 20, length: 2000)
        for s in 0..<20 {
            let v = Float(s < 10 ? 0.1 : 0.8)
            h.add([Float](repeating: v, count: 200), frames: 100, channels: 2, at: Int64(s * 100))
        }
        let v = h.finish()
        XCTAssertEqual(v.count, 20)
        XCTAssertGreaterThan(v[15], 0.9)
        XCTAssertLessThan(v[3], 0.2)
        XCTAssertEqual(HillBuilder(points: 5, length: 0).finish(), [0, 0, 0, 0, 0])
    }
}
