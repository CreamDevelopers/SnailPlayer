import Foundation

/// Decoded sound: interleaved float samples from any point on. One thread at a time.
public protocol PCMSource: AnyObject {
    var sampleRate: Double { get }
    var channels: Int { get }
    /// In frames; the best guess when the file does not say.
    var length: Int64 { get }
    func seek(_ frame: Int64) throws
    /// Returns the frames read, 0 at the end.
    func read(_ out: UnsafeMutablePointer<Float>, _ frames: Int) throws -> Int
}

/// A song that can go round: at the loop's end it continues at its start without a gap, crossfaded when asked to.
/// What `read` returns is always one unbroken stretch of the song, and it says where that stretch begins.
public final class LoopingReader {
    public let source: PCMSource
    /// Where the next read begins (frames).
    public private(set) var position: Int64 = 0
    public private(set) var loop: LoopPoints?
    /// Times gone round.
    public private(set) var rounds = 0

    private var from: Int64 = 0, to: Int64 = 0, fade: Int64 = 0
    private var before: [Float] = []   // the music just before the loop's start, for the crossfade
    private var mixed: [Float] = []    // the crossfade being given out
    private var mixedAt = 0
    private var ended = false

    public init(_ source: PCMSource) { self.source = source }

    public func seek(_ frame: Int64) throws {
        mixed = []
        mixedAt = 0
        ended = false
        position = max(0, source.length > 0 ? min(frame, source.length) : frame)
        try source.seek(position)
    }

    /// Sets the loop and goes to `frame` (the start of the loop when that lies beyond its end).
    public func setLoop(_ l: LoopPoints?, at frame: Int64) throws {
        loop = nil
        before = []
        fade = 0
        if let l {
            from = Int64((l.start * source.sampleRate).rounded())
            to = l.end > 0 ? Int64((l.end * source.sampleRate).rounded()) : source.length
            if source.length > 0 { to = min(to, source.length) }
            if to - from > Int64(source.sampleRate / 50) {
                loop = l
                fade = min(Int64(l.crossfade * source.sampleRate), from, (to - from) / 2)
                if fade > 0 {
                    before = [Float](repeating: 0, count: Int(fade) * source.channels)
                    try source.seek(from - fade)
                    _ = try fill(&before, Int(fade))
                }
            }
        }
        try seek(loop != nil && frame >= to ? from : frame)
    }

    private func fill(_ buffer: inout [Float], _ frames: Int) throws -> Int {
        let ch = source.channels
        var done = 0
        try buffer.withUnsafeMutableBufferPointer { b in
            while done < frames {
                let n = try source.read(b.baseAddress! + done * ch, frames - done)
                if n <= 0 { break }
                done += n
            }
        }
        return done
    }

    public func read(_ out: UnsafeMutablePointer<Float>, _ frames: Int) throws -> (count: Int, start: Int64) {
        let ch = source.channels
        while true {
            if mixedAt < mixed.count {
                let left = (mixed.count - mixedAt) / ch
                let n = min(frames, left)
                mixed.withUnsafeBufferPointer { out.update(from: $0.baseAddress! + mixedAt, count: n * ch) }
                mixedAt += n * ch
                let start = to - Int64(left)
                if mixedAt >= mixed.count {
                    mixed = []
                    mixedAt = 0
                }
                return (n, start)
            }
            if ended { return (0, position) }
            var want = Int64(frames)
            if loop != nil {
                let stop = to - fade
                if position >= stop {
                    try goRound()
                    continue
                }
                want = min(want, stop - position)
            }
            let n = try source.read(out, Int(want))
            let start = position
            position += Int64(max(0, n))
            if n > 0 { return (n, start) }
            // The file ends before the loop does.
            if loop != nil, position > from + Int64(source.sampleRate / 50) {
                to = position
                fade = 0
                continue
            }
            ended = true
            return (0, position)
        }
    }

    private func goRound() throws {
        if fade > 0 {
            let ch = source.channels
            var tail = [Float](repeating: 0, count: Int(fade) * ch)
            _ = try fill(&tail, Int(fade))
            for i in 0..<Int(fade) {
                let t = (Double(i) + 0.5) / Double(fade) * .pi / 2
                let (a, b) = (Float(cos(t)), Float(sin(t)))
                for c in 0..<ch { tail[i * ch + c] = tail[i * ch + c] * a + before[i * ch + c] * b }
            }
            mixed = tail
            mixedAt = 0
        }
        position = from
        try source.seek(from)
        rounds += 1
    }
}
