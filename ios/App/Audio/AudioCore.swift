import AVFoundation
import CSnail
import SnailCore

/// Turns songs into sound. A thread of its own decodes about a second ahead into a ring that the audio thread empties, so
/// songs follow each other and loop without a gap. All methods may be called from any thread; the callbacks come on the main queue.
final class AudioCore {
    struct Song {
        var token: Int
        var url: URL
        var gain: Float = 1
        var vocalGain: Float = 1
        var accompanimentGain: Float = 1
    }

    static let rate = 48000.0
    private static let ahead: UInt32 = 48000

    /// This song is now heard (it may have followed the last by itself).
    var onStart: ((Int) -> Void)?
    /// The last song has been heard to its end.
    var onEnd: ((Int) -> Void)?
    var onError: ((Int, Error) -> Void)?

    let engine = AVAudioEngine()
    let pitch = AVAudioUnitTimePitch()
    let varispeed = AVAudioUnitVarispeed()
    let eq = AVAudioUnitEQ(numberOfBands: 10)
    private let ring: OpaquePointer
    private var node: AVAudioSourceNode!

    // ---- shared, under `lock`
    private let lock = NSCondition()
    private var jobs: [() -> Void] = []
    private var closed = false
    private var playing = false
    /// Where stretches of songs begin in the ring.
    private struct Stretch {
        var frame: UInt64
        var token: Int
        var time: Double
    }
    private var stretches: [Stretch] = []
    /// Asked for and not yet done: what the position is until then.
    private var pending: (token: Int, time: Double, jobs: Int)?
    private var speed = 1.0
    private var latency = 0.0
    private var volumes: (Float, Float) = (1, 1)

    // ---- the decoding thread's
    private var song: Song?
    private var reader: LoopingReader?
    private var converter: Converter?
    private var usesStems = false
    private var next: Song?
    private var loops: [Int: LoopPoints] = [:]
    private var ended = false, reported = false
    private var heard = 0
    private let input = UnsafeMutablePointer<Float>.allocate(capacity: 4096 * 4)
    /// Which songs were opened as their two parts.
    private var inParts: [Int: Bool] = [:]
    private var four = [Float](repeating: 0, count: 4096 * 4)
    private var lastTime = -1.0

    init() {
        ring = snail_ring_new(Self.ahead + 4096)!
        let r = ring
        node = AVAudioSourceNode(format: AVAudioFormat(standardFormatWithSampleRate: Self.rate, channels: 2)!) { silent, _, frames, list in
            let b = UnsafeMutableAudioBufferListPointer(list)
            guard b.count >= 2, let l = b[0].mData?.assumingMemoryBound(to: Float.self), let rr = b[1].mData?.assumingMemoryBound(to: Float.self) else { return noErr }
            _ = snail_ring_render(r, l, rr, frames)
            return noErr
        }
        for n in [node, pitch, varispeed, eq] as [AVAudioNode] { engine.attach(n) }
        pitch.bypass = true
        varispeed.bypass = true
        eq.bypass = true
        connect()
        let t = Thread { [weak self] in
            while let me = self, me.turn() {}
        }
        t.name = "SnailPlayer decoder"
        t.qualityOfService = .userInitiated
        t.stackSize = 1 << 22
        t.start()
    }

    deinit {
        engine.stop()
        snail_ring_free(ring)
        input.deallocate()
    }

    /// Ends the thread; the object can go after this.
    func close() {
        lock.lock()
        closed = true
        lock.broadcast()
        lock.unlock()
        engine.stop()
    }

    private func connect() {
        let f = AVAudioFormat(standardFormatWithSampleRate: Self.rate, channels: 2)
        engine.connect(node, to: pitch, format: f)
        engine.connect(pitch, to: varispeed, format: f)
        engine.connect(varispeed, to: eq, format: f)
        engine.connect(eq, to: engine.mainMixerNode, format: f)
    }

    /// After the audio system changed its route or format.
    func reconnect() {
        engine.stop()
        connect()
    }

    // ================================================================ commands

    private func job(_ token: Int? = nil, time: Double = 0, _ work: @escaping () -> Void) {
        lock.lock()
        if let token { pending = (token, time, (pending?.jobs ?? 0) + 1) }
        jobs.append { [unowned self] in
            work()
            guard token != nil else { return }
            lock.lock()
            if let p = pending { pending = p.jobs > 1 ? (p.token, p.time, p.jobs - 1) : nil }
            lock.unlock()
        }
        lock.broadcast()
        lock.unlock()
    }

    func load(_ s: Song, at time: Double, loop: LoopPoints?, stems: Bool) {
        job(s.token, time: time) { [unowned self] in
            usesStems = stems
            loops = loop.map { [s.token: $0] } ?? [:]
            next = nil
            lastSong = nil
            heard = 0
            broken = nil
            inParts = [:]
            open(s, at: time)
        }
    }

    func unload() {
        job { [unowned self] in
            song = nil
            reader = nil
            next = nil
            lastSong = nil
            snail_ring_flush(ring)
            heard = 0
            lock.lock()
            stretches = []
            lock.unlock()
        }
    }

    /// The song to follow without a gap.
    func setNext(_ s: Song?, loop: LoopPoints?) {
        job { [unowned self] in
            if let s { loops[s.token] = loop }
            guard let song, heard != 0, song.token != heard else {
                next = s
                if s != nil, ended, !reported { startNext() }
                return
            }
            // Already decoding the song after the one heard.
            if song.token == s?.token { return }
            let (_, t) = position()
            if let now = played { open(now, at: t) }
            next = s
        }
    }

    func seek(_ time: Double, token: Int) {
        job(token, time: time) { [unowned self] in
            guard let now = played ?? song else { return }
            open(now, at: time)
        }
    }

    func setLoop(_ l: LoopPoints?, token: Int) {
        job { [unowned self] in
            guard loops[token] != l else { return }
            loops[token] = l
            guard let now = played ?? song, now.token == token else { return }
            open(now, at: position().time)
        }
    }

    func setStems(_ on: Bool) {
        job { [unowned self] in
            guard usesStems != on else { return }
            usesStems = on
            if let now = played ?? song { open(now, at: position().time) }
        }
    }

    func setVolumes(vocal: Float, accompaniment: Float) {
        job { [unowned self] in
            volumes = (vocal, accompaniment)
            applyGains()
        }
    }

    func setPlaying(_ on: Bool) {
        snail_ring_play(ring, on)
        lock.lock()
        playing = on
        lock.broadcast()
        lock.unlock()
    }

    func setSpeed(_ s: Double, keepPitch: Bool) {
        pitch.bypass = !keepPitch || s == 1
        varispeed.bypass = keepPitch || s == 1
        pitch.rate = keepPitch ? Float(s) : 1
        varispeed.rate = keepPitch ? 1 : Float(s)
        lock.lock()
        speed = s
        lock.unlock()
    }

    func setLatency(_ s: Double) {
        lock.lock()
        latency = s
        lock.unlock()
    }

    // ================================================================ the state

    /// Seconds in the song that is heard now, smooth between the audio thread's visits.
    func position() -> (token: Int, time: Double) {
        lock.lock()
        defer { lock.unlock() }
        if let p = pending { return (p.token, p.time) }
        var frame: UInt64 = 0, at = 0.0
        snail_ring_position(ring, &frame, &at)
        guard let first = stretches.first else { return (0, 0) }
        var f = Double(frame)
        if playing, at > 0 { f += min(0.25, max(0, snail_now() - at)) * Self.rate * speed }
        f -= latency * Self.rate * speed
        f = min(f, Double(snail_ring_written(ring)))
        let s = stretches.last { Double($0.frame) <= f } ?? first
        return (s.token, s.time + max(0, f - Double(s.frame)) / Self.rate)
    }

    func level() -> (all: Float, low: Float) {
        var a: Float = 0, l: Float = 0
        snail_ring_level(ring, &a, &l)
        return (a, l)
    }

    // ================================================================ the decoding thread

    private var lastSong: Song?
    /// The song that is heard, when it is one of the two known.
    private var played: Song? { song?.token == heard ? song : lastSong?.token == heard ? lastSong : nil }

    private func turn() -> Bool {
        lock.lock()
        if jobs.isEmpty && !closed {
            let busy = reader != nil && !ended && snail_ring_space(ring) >= 4096
            if !busy { lock.wait(until: Date(timeIntervalSinceNow: playing ? 0.03 : 0.5)) }
        }
        let work = jobs
        jobs = []
        let done = closed
        lock.unlock()
        if done { return false }
        for w in work { w() }
        if reader != nil, !ended, snail_ring_space(ring) >= 4096 { decode() }
        notice()
        return true
    }

    private func open(_ s: Song, at time: Double) {
        snail_ring_flush(ring)
        lock.lock()
        stretches = []
        lock.unlock()
        song = s
        ended = false
        reported = false
        lastTime = -1
        do {
            let source = try SoundFile.open(s.url, stems: usesStems)
            let r = LoopingReader(source)
            let frame = Int64((time * source.sampleRate).rounded())
            try r.setLoop(loops[s.token], at: frame)
            // At its very end a song would end at once.
            if r.loop == nil, source.length > 0, r.position >= source.length { try r.seek(max(0, source.length - Int64(source.sampleRate / 4))) }
            reader = r
            inParts[s.token] = source.channels == 4
            converter = Converter(from: source.sampleRate, to: Self.rate, channels: source.channels)
            mark(s.token, Double(r.position) / source.sampleRate, snail_ring_written(ring))
            applyGains()
        } catch {
            reader = nil
            fail(s, error)
        }
    }

    private func fail(_ s: Song, _ e: Error) {
        ended = true
        reported = true
        DispatchQueue.main.async { [weak self] in self?.onError?(s.token, e) }
    }

    private func applyGains() {
        // The gains of the next song wait until it is heard.
        guard let s = played ?? song else { return }
        if inParts[s.token] == true {
            snail_ring_gains(ring, s.gain * s.vocalGain * volumes.0, s.gain * s.accompanimentGain * volumes.1)
        } else {
            snail_ring_gains(ring, s.gain, s.gain)
        }
    }

    private func mark(_ token: Int, _ time: Double, _ frame: UInt64) {
        lock.lock()
        stretches.append(.init(frame: frame, token: token, time: time))
        lock.unlock()
    }

    private func decode() {
        guard let reader, let converter, let s = song else { return }
        do {
            let ch = reader.source.channels
            let ask = max(256, min(4096, Int(3000 * reader.source.sampleRate / Self.rate)))
            let (n, start) = try reader.read(input, ask)
            if n == 0 {
                write(converter.finish(), ch)
                ended = true
                startNext()
                return
            }
            let time = Double(start) / reader.source.sampleRate
            if lastTime >= 0, abs(time - lastTime) > 0.0005 { mark(s.token, time, snail_ring_written(ring) + UInt64(converter.owed)) }
            lastTime = time + Double(n) / reader.source.sampleRate
            write(converter.convert(input, n), ch)
        } catch {
            self.reader = nil
            fail(s, error)
        }
    }

    private func write(_ x: UnsafeBufferPointer<Float>, _ ch: Int) {
        var from = 0
        let total = x.count / ch
        while from < total {
            // `decode` runs only with room for one block; a converter's rest may need to wait a moment for more.
            let n = min(4096, total - from, Int(snail_ring_space(ring)))
            if n == 0 { return }
            for i in 0..<n {
                let s = (from + i) * ch
                switch ch {
                case 4: for c in 0..<4 { four[i * 4 + c] = x[s + c] }
                default:
                    four[i * 4] = x[s]
                    four[i * 4 + 1] = x[s + ch - 1]
                    four[i * 4 + 2] = 0
                    four[i * 4 + 3] = 0
                }
            }
            four.withUnsafeBufferPointer { snail_ring_write(ring, $0.baseAddress!, UInt32(n)) }
            from += n
        }
    }

    private func startNext() {
        guard let n = next else { return }
        next = nil
        do {
            let source = try SoundFile.open(n.url, stems: usesStems)
            let r = LoopingReader(source)
            try r.setLoop(loops[n.token], at: 0)
            lastSong = song
            song = n
            reader = r
            inParts[n.token] = source.channels == 4
            converter = Converter(from: source.sampleRate, to: Self.rate, channels: source.channels)
            ended = false
            reported = false
            lastTime = -1
            mark(n.token, 0, snail_ring_written(ring))
        } catch {
            // Say so once the song before it has been heard.
            broken = (n, error)
        }
    }

    private var broken: (Song, Error)?

    /// Tells what is heard now, and when everything has been.
    private func notice() {
        guard song != nil else { return }
        let now = position().token
        if now != 0, now != heard {
            heard = now
            applyGains()
            DispatchQueue.main.async { [weak self] in self?.onStart?(now) }
        }
        if ended, !reported {
            var frame: UInt64 = 0, at = 0.0
            snail_ring_position(ring, &frame, &at)
            // The position is that of the last visit; one block later it is all out.
            if frame + 1 >= snail_ring_written(ring) {
                reported = true
                if let (b, e) = broken {
                    broken = nil
                    DispatchQueue.main.async { [weak self] in self?.onError?(b.token, e) }
                } else {
                    let t = song!.token
                    DispatchQueue.main.async { [weak self] in self?.onEnd?(t) }
                }
            }
        }
        lock.lock()
        if stretches.count > 64 { stretches.removeFirst(stretches.count - 64) }
        lock.unlock()
    }
}

/// Sample rate conversion of an interleaved stream.
private final class Converter {
    private let c: AVAudioConverter?
    private let inFormat: AVAudioFormat?, outFormat: AVAudioFormat?
    private let channels: Int
    private let ratio: Double
    private var inBuffer: AVAudioPCMBuffer?, outBuffer: AVAudioPCMBuffer?
    private var given = 0.0
    private var got = 0

    /// Output frames that the input so far will still give.
    var owed: Int { c == nil ? 0 : max(0, Int((given * ratio).rounded()) - got) }

    init(from: Double, to: Double, channels: Int) {
        self.channels = channels
        ratio = to / from
        guard from != to, let layout = AVAudioChannelLayout(layoutTag: kAudioChannelLayoutTag_DiscreteInOrder | UInt32(channels)) else {
            (c, inFormat, outFormat) = (nil, nil, nil)
            return
        }
        let a = AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: from, interleaved: true, channelLayout: layout)
        let b = AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: to, interleaved: true, channelLayout: layout)
        (inFormat, outFormat) = (a, b)
        c = AVAudioConverter(from: a, to: b)
        c?.sampleRateConverterQuality = AVAudioQuality.high.rawValue
        inBuffer = AVAudioPCMBuffer(pcmFormat: a, frameCapacity: 4096)
        outBuffer = AVAudioPCMBuffer(pcmFormat: b, frameCapacity: AVAudioFrameCount(4096 * ratio) + 4096)
    }

    func convert(_ x: UnsafePointer<Float>, _ frames: Int) -> UnsafeBufferPointer<Float> {
        guard c != nil, let inBuffer else { return UnsafeBufferPointer(start: x, count: frames * channels) }
        inBuffer.floatChannelData![0].update(from: x, count: frames * channels)
        inBuffer.frameLength = AVAudioFrameCount(frames)
        given += Double(frames)
        return run(inBuffer)
    }

    func finish() -> UnsafeBufferPointer<Float> { c == nil ? UnsafeBufferPointer(start: nil, count: 0) : run(nil) }

    private func run(_ b: AVAudioPCMBuffer?) -> UnsafeBufferPointer<Float> {
        guard let c, let outBuffer else { return UnsafeBufferPointer(start: nil, count: 0) }
        var give = b
        outBuffer.frameLength = 0
        var e: NSError?
        c.convert(to: outBuffer, error: &e) { _, status in
            defer { give = nil }
            status.pointee = give != nil ? .haveData : b == nil ? .endOfStream : .noDataNow
            return give
        }
        got += Int(outBuffer.frameLength)
        return UnsafeBufferPointer(start: outBuffer.floatChannelData![0], count: Int(outBuffer.frameLength) * channels)
    }
}
