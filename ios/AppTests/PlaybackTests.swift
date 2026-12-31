import AVFoundation
import SnailCore
import XCTest
@testable import SnailPlayer

private let songs: URL = {
    let p = ProcessInfo.processInfo.environment["SNAIL_SONGS"] ?? ""
    return URL(filePath: p)
}()

/// Songs written at one sample per value, to know exactly what is played.
private func write(_ name: String, rate: Double, seconds: Double, _ f: (Double) -> Float) throws -> URL {
    let u = FileManager.default.temporaryDirectory.appending(path: name)
    try? FileManager.default.removeItem(at: u)
    let format = AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: rate, channels: 2, interleaved: false)!
    let file = try AVAudioFile(forWriting: u, settings: [AVFormatIDKey: kAudioFormatLinearPCM, AVSampleRateKey: rate, AVNumberOfChannelsKey: 2, AVLinearPCMBitDepthKey: 32, AVLinearPCMIsFloatKey: true], commonFormat: .pcmFormatFloat32, interleaved: false)
    let n = Int(rate * seconds)
    let b = AVAudioPCMBuffer(pcmFormat: format, frameCapacity: AVAudioFrameCount(n))!
    b.frameLength = AVAudioFrameCount(n)
    for i in 0..<n { for c in 0..<2 { b.floatChannelData![c][i] = f(Double(i) / rate) } }
    try file.write(from: b)
    return u
}

final class SourceTests: XCTestCase {
    private func all(_ s: PCMSource) throws -> [Float] {
        var out: [Float] = []
        let b = UnsafeMutablePointer<Float>.allocate(capacity: 1000 * s.channels)
        defer { b.deallocate() }
        while case let n = try s.read(b, 1000), n > 0 { out += UnsafeBufferPointer(start: b, count: n * s.channels) }
        return out
    }

    func testEveryKindOpens() throws {
        for (name, seconds) in [("yoru.kt4", 20.0), ("sora.kt3", 20), ("rain.mp3", 6), ("short.m4a", 4), ("plain.flac", 3), ("count-h264.mp4", 12)] {
            let s = try SoundFile.open(songs.appending(path: name))
            XCTAssertEqual(Double(s.length) / s.sampleRate, seconds, accuracy: 0.15, name)
            let x = try all(s)
            XCTAssertEqual(Double(x.count / s.channels) / s.sampleRate, seconds, accuracy: 0.15, name)
            XCTAssertGreaterThan(x.map(abs).max() ?? 0, 0.05, name)
            XCTAssertLessThan(x.map(abs).max() ?? 9, 1.2, name)
        }
    }

    func testSeekingGivesTheSameSamples() throws {
        for name in ["yoru.kt4", "plain.flac", "rain.mp3"] {
            let s = try SoundFile.open(songs.appending(path: name))
            let x = try all(s)
            let b = UnsafeMutablePointer<Float>.allocate(capacity: 512 * s.channels)
            defer { b.deallocate() }
            for at in [Int64(40000), 1234, 90000] {
                try s.seek(at)
                let n = try s.read(b, 512)
                XCTAssertGreaterThan(n, 0)
                for i in 0..<n * s.channels { XCTAssertEqual(b[i], x[Int(at) * s.channels + i], accuracy: 0.002, "\(name) \(at)") }
            }
        }
    }

    func testPartsLieSideBySide() throws {
        let u = songs.appending(path: "yoru.kt4")
        let s = try SoundFile.open(u, stems: true)
        XCTAssertEqual(s.channels, 4)
        let x = try all(s), main = try all(SoundFile.open(u))
        XCTAssertEqual(x.count, main.count * 2)
        // The tests' accompaniment is the song itself.
        for i in stride(from: 0, to: main.count / 2, by: 997) { XCTAssertEqual(x[i * 4 + 2], main[i * 2], accuracy: 1e-6) }
        XCTAssertGreaterThan(stride(from: 0, to: x.count, by: 4).map { abs(x[$0]) }.max()!, 0.05)
        XCTAssertEqual(try SoundFile.open(songs.appending(path: "sora.kt3"), stems: true).channels, 2)
    }

    func testDamagedFiles() throws {
        let good = try Data(contentsOf: songs.appending(path: "yoru.kt4"))
        let u = FileManager.default.temporaryDirectory.appending(path: "bad.kt4")
        for n in [0, 3, 47, 48, 500, good.count / 2, good.count - 1] {
            try good.prefix(n).write(to: u)
            if let s = try? SoundFile.open(u) { _ = try? all(s) }
            VideoTrack.open(u)?.close()
        }
        try Data("not music".utf8).write(to: FileManager.default.temporaryDirectory.appending(path: "bad.mp3"))
        XCTAssertThrowsError(try SoundFile.open(FileManager.default.temporaryDirectory.appending(path: "bad.mp3")))
    }
}

final class VideoTests: XCTestCase {
    /// The number written into the picture as blocks of light and dark.
    private func number(_ b: CVPixelBuffer) -> Int {
        CVPixelBufferLockBaseAddress(b, .readOnly)
        defer { CVPixelBufferUnlockBaseAddress(b, .readOnly) }
        let p = CVPixelBufferGetBaseAddressOfPlane(b, 0)!.assumingMemoryBound(to: UInt8.self), row = CVPixelBufferGetBytesPerRowOfPlane(b, 0)
        return (0..<10).reduce(0) { $0 | (p[60 * row + $1 * 64 + 32] > 125 ? 1 << $1 : 0) }
    }

    private func wait(_ v: VideoTrack, _ t: Double, _ want: Int) -> Int {
        let until = Date().addingTimeInterval(4)
        var got = -1
        while Date() < until {
            if let f = v.frame(at: t).frame { got = number(f.picture) }
            if got == want { return got }
            usleep(4000)
        }
        return got
    }

    func testPicturesBelongToTheirTime() throws {
        for name in ["count.kt4", "count-h264.mp4"] {
            let v = try XCTUnwrap(VideoTrack.open(songs.appending(path: name)), name)
            XCTAssertEqual(v.size, CGSize(width: 640, height: 360))
            v.start()
            defer { v.close() }
            // From the start, ahead, back, inside one group of pictures, the end, beyond it, and the start again.
            for n in [0, 1, 2, 3, 40, 200, 199, 150, 151, 90, 358, 359, 5, 300, 0] {
                XCTAssertEqual(wait(v, (Double(n) + 0.5) / 30, n), n, name)
            }
            XCTAssertEqual(wait(v, 60, 359), 359, name)
            XCTAssertEqual(wait(v, 1.01, 30), 30, name)
        }
    }

    func testPlayingNeverGoesBackwards() throws {
        for name in ["count.kt4", "count-h264.mp4"] {
            let v = try XCTUnwrap(VideoTrack.open(songs.appending(path: name)))
            v.start()
            defer { v.close() }
            _ = wait(v, 0, 0)
            let start = Date()
            var last = 0, worst = 0
            while case let t = -start.timeIntervalSinceNow, t < 5 {
                if let f = v.frame(at: t).frame {
                    let n = number(f.picture)
                    XCTAssertGreaterThanOrEqual(n, last, name)
                    last = n
                    if t > 0.5 { worst = max(worst, Int(t * 30) - n) }
                }
                usleep(8000)
            }
            XCTAssertGreaterThan(last, 140, name)
            print("SNAIL \(name): at most \(worst) pictures late")
            XCTAssertLessThan(worst, 20, name)
        }
    }

    func testStill() throws {
        let v = try XCTUnwrap(VideoTrack.open(songs.appending(path: "count.kt4")))
        XCTAssertEqual(number(try XCTUnwrap(v.still(at: 3.35))), 100)
    }

    func testNoVideoInSongs() { XCTAssertNil(VideoTrack.open(songs.appending(path: "sora.kt3"))) }
}

/// The engine with real time replaced by asking for its output.
final class CoreTests: XCTestCase {
    private var core: AudioCore!
    private var started: [Int] = [], ended: [Int] = [], failed: [Int] = []
    private let format = AVAudioFormat(standardFormatWithSampleRate: 48000, channels: 2)!

    override func setUpWithError() throws {
        core = AudioCore()
        core.onStart = { [unowned self] in started.append($0) }
        core.onEnd = { [unowned self] in ended.append($0) }
        core.onError = { [unowned self] t, _ in failed.append(t) }
        try core.engine.enableManualRenderingMode(.realtime, format: format, maximumFrameCount: 512)
        try core.engine.start()
    }

    override func tearDown() {
        core.close()
        core = nil
    }

    private func spin(_ s: Double) { RunLoop.current.run(until: Date().addingTimeInterval(s)) }

    /// Plays for `seconds` (as fast as the decoder allows) and returns the left channel.
    private func render(_ seconds: Double) -> [Float] {
        var out: [Float] = []
        let b = AVAudioPCMBuffer(pcmFormat: format, frameCapacity: 512)!
        let total = Int(seconds * 48000)
        while out.count < total {
            let n = min(512, total - out.count)
            b.frameLength = AVAudioFrameCount(n)
            var e: OSStatus = 0
            _ = core.engine.manualRenderingBlock(AVAudioFrameCount(n), b.mutableAudioBufferList, &e)
            out += UnsafeBufferPointer(start: b.floatChannelData![0], count: n)
            if out.count % 4096 < 512 { spin(0.012) }
        }
        return out
    }

    func testSongsFollowWithoutAGap() throws {
        // Two halves of one long wave, the second at the rate of a CD.
        let f = 200.0
        let a = try write("a.wav", rate: 48000, seconds: 2) { Float(0.5 * sin(2 * .pi * f * $0)) }
        let b = try write("b.wav", rate: 48000, seconds: 2) { Float(0.5 * sin(2 * .pi * f * $0)) }
        let c = try write("c.wav", rate: 44100, seconds: 1) { Float(0.5 * sin(2 * .pi * f * $0)) }
        core.load(.init(token: 1, url: a), at: 0, loop: nil, stems: false)
        core.setNext(.init(token: 2, url: b), loop: nil)
        core.setPlaying(true)
        spin(0.3)
        var x = render(2.5)
        spin(0.2)
        XCTAssertEqual(started, [1, 2])
        XCTAssertEqual(core.position().token, 2)
        XCTAssertEqual(core.position().time, 0.5, accuracy: 0.28)  // it runs on for at most 0.25 s without the audio thread
        core.setNext(.init(token: 3, url: c), loop: nil)
        spin(0.2)
        x += render(3)
        spin(0.3)
        XCTAssertEqual(started, [1, 2, 3])
        XCTAssertEqual(ended, [3])
        // No jump larger than the wave itself makes, from the fade-in to the end.
        let from = x.firstIndex { abs($0) > 0.01 } ?? 0
        let step = 0.5 * 2 * .pi * f / 48000 * 1.35
        var worst = 0.0
        for i in from + 600..<from + Int(4.9 * 48000) where i < x.count { worst = max(worst, Double(abs(x[i] - x[i - 1]))) }
        XCTAssertLessThan(worst, step)
        // And no silence: every 5 ms holds a whole period.
        for s in stride(from: from + 600, to: from + Int(4.9 * 48000), by: 240) { XCTAssertGreaterThan(x[s..<s + 240].map(abs).max()!, 0.4) }
    }

    func testLoopGoesRound() throws {
        let a = try write("ramp.wav", rate: 48000, seconds: 4) { Float($0 / 4) }
        core.load(.init(token: 5, url: a), at: 0.5, loop: .init(start: 1, end: 1.5), stems: false)
        core.setPlaying(true)
        spin(0.3)
        let x = render(3)
        XCTAssertTrue(ended.isEmpty)
        XCTAssertLessThan(x.max()!, 1.5 / 4 + 0.002)
        XCTAssertEqual(x.last!, Float((1 + (0.5 + 3 - 1).truncatingRemainder(dividingBy: 0.5)) / 4), accuracy: 0.13)
        let p = core.position()
        XCTAssertEqual(p.token, 5)
        XCTAssert((0.99...1.51).contains(p.time), "\(p.time)")
        core.setLoop(nil, token: 5)
        spin(0.3)
        XCTAssertGreaterThan(render(2).max()!, 0.6)
    }

    func testSeekStemsAndChangesOfMind() throws {
        let kt = songs.appending(path: "yoru.kt4"), short = songs.appending(path: "short.m4a")
        core.load(.init(token: 1, url: kt), at: 5, loop: nil, stems: false)
        XCTAssertEqual(core.position().time, 5)
        spin(0.4)
        XCTAssertEqual(core.position().time, 5, accuracy: 0.01)
        XCTAssertEqual(core.position().token, 1)
        core.setPlaying(true)
        XCTAssertGreaterThan(render(0.5).map(abs).max()!, 0.05)
        core.setVolumes(vocal: 0, accompaniment: 0)
        core.setStems(true)
        spin(0.4)
        _ = render(0.3)
        XCTAssertLessThan(render(0.3).map(abs).max()!, 0.001)
        XCTAssertEqual(core.position().time, 6.1, accuracy: 0.6)
        core.seek(19.9, token: 1)
        core.setNext(.init(token: 2, url: short), loop: nil)
        spin(0.4)
        // The next song is already being decoded; then there shall be none.
        core.setNext(nil, loop: nil)
        spin(0.4)
        _ = render(1)
        spin(0.3)
        XCTAssertEqual(started, [1])
        XCTAssertEqual(ended, [1])
    }

    func testMissingFiles() throws {
        core.load(.init(token: 1, url: URL(filePath: "/nowhere.mp3")), at: 0, loop: nil, stems: false)
        spin(0.3)
        XCTAssertEqual(failed, [1])
        core.load(.init(token: 2, url: songs.appending(path: "plain.flac")), at: 2.8, loop: nil, stems: false)
        core.setNext(.init(token: 3, url: URL(filePath: "/nowhere.kt4")), loop: nil)
        core.setPlaying(true)
        spin(0.3)
        _ = render(1)
        spin(0.3)
        XCTAssertEqual(started, [2])
        XCTAssertEqual(failed, [1, 3])
    }

    func testBothKindsOfSpeed() throws {
        let a = try write("tone.wav", rate: 48000, seconds: 6) { Float(0.5 * sin(2 * .pi * 400 * $0)) }
        func pitch(_ x: ArraySlice<Float>) -> Double {
            let y = Array(x)
            return Double((1..<y.count).filter { y[$0 - 1] < 0 && y[$0] >= 0 }.count) / (Double(y.count) / 48000)
        }
        core.load(.init(token: 1, url: a), at: 0, loop: nil, stems: false)
        core.setSpeed(0.5, keepPitch: false)
        core.setPlaying(true)
        spin(0.3)
        XCTAssertEqual(pitch(render(1.5).suffix(48000)), 200, accuracy: 8)
        core.setSpeed(0.5, keepPitch: true)
        XCTAssertEqual(pitch(render(1.5).suffix(48000)), 400, accuracy: 12)
        core.setSpeed(1, keepPitch: true)
        XCTAssertEqual(pitch(render(1.5).suffix(48000)), 400, accuracy: 4)
    }
}
