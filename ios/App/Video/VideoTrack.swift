import AVFoundation
import CoreVideo
import SnailCodecs
import SnailCore
import VideoToolbox

/// Decodes the pictures of a song's video around the time it is asked for, on a thread of its own.
final class VideoTrack {
    struct Frame {
        var time: Double, end: Double
        var picture: CVPixelBuffer
    }

    let size: CGSize
    /// Quarter turns clockwise.
    let turns: Int
    private let data: NSData
    private let index: Mp4Index
    private let standAlone: Bool
    private let decoder: PictureDecoder
    private let lock = NSCondition()
    private var want = 0.0, asked = false, closed = false
    private var queue: [Frame] = []
    private var shown: Frame?
    private var failures = 0
    private static let ahead = 6

    /// nil when there is no video in the file, or none that can be shown.
    static func open(_ url: URL) -> VideoTrack? {
        let ext = url.pathExtension.lowercased()
        guard ["kt4", "mp4", "m4v", "mov"].contains(ext), let data = try? NSData(contentsOf: url, options: .alwaysMapped) else { return nil }
        if ext == "kt4" {
            guard let k = Kt3File(data), let m = k.media else { return nil }
            return VideoTrack(data, m, standAlone: k.framesStandAlone)
        }
        return VideoTrack(data, 0..<data.length, standAlone: false)
    }

    init?(_ data: NSData, _ range: Range<Int>, standAlone: Bool) {
        guard let i = Mp4Index(data, range) else { return nil }
        let d: PictureDecoder?
        switch i.codec {
        case "vp09": d = Vp9Decoder(i.config)
        case "avc1", "avc3", "hvc1", "hev1": d = SystemDecoder(i)
        default: d = nil
        }
        guard let d else { return nil }
        self.data = data
        index = i
        decoder = d
        first = i.samples.map(\.time).min() ?? 0
        self.standAlone = standAlone
        turns = i.turns
        size = i.turns % 2 == 0 ? CGSize(width: i.width, height: i.height) : CGSize(width: i.height, height: i.width)
    }

    func start() {
        let t = Thread { [weak self] in
            var next = 0
            while let me = self, me.turn(&next) {}
        }
        t.name = "SnailPlayer video"
        t.qualityOfService = .userInitiated
        t.stackSize = 1 << 20
        t.start()
    }

    func close() {
        lock.lock()
        closed = true
        lock.broadcast()
        lock.unlock()
    }

    /// The picture for `t`, and whether it is another one than last time. Never waits for the decoder.
    func frame(at t: Double) -> (frame: Frame?, isNew: Bool) {
        lock.lock()
        defer { lock.unlock() }
        want = t
        asked = true
        var isNew = false
        // Newest first; pictures of the time before a jump back are of no use.
        if let i = queue.lastIndex(where: { $0.time <= t + 0.002 }) {
            shown = queue[i]
            queue.removeSubrange(0...i)
            isNew = true
        }
        lock.signal()
        return (shown, isNew)
    }

    var isBroken: Bool {
        lock.lock()
        defer { lock.unlock() }
        return failures > 30
    }

    /// One picture, for a thumbnail. Only before `start`.
    func still(at t: Double) -> CVPixelBuffer? {
        let key = index.key(for: t), to = index.sample(for: t, from: key)
        var out: CVPixelBuffer?
        for i in key...to where !standAlone || i == key || i == to {
            for f in decode(i, output: i == to) { out = f.picture }
        }
        return out ?? decoder.drain().last?.picture
    }

    // ================================================================ the thread

    private func turn(_ next: inout Int) -> Bool {
        lock.lock()
        while !closed, !asked || failures > 30 || ((queue.count >= Self.ahead || next >= index.samples.count) && !needsJump(next)) {
            asked = false
            lock.wait()
        }
        if closed {
            lock.unlock()
            return false
        }
        let t = want
        let jump = needsJump(next)
        if jump { queue.removeAll() }
        lock.unlock()

        let key = index.key(for: t)
        if jump {
            decoder.reset()
            next = key
        } else if key > next {
            next = key  // too slow, or skipped ahead: the pictures between will not be seen
        }
        if standAlone, next > key {
            // Any picture needs only the key frame.
            next = max(next, index.sample(for: t, from: key))
        }
        guard next < index.samples.count else { return true }
        let s = index.samples[next]
        let frames = decode(next, output: s.time + max(s.duration, 0.001) > t)
        next += 1
        let rest = next >= index.samples.count ? decoder.drain() : []
        lock.lock()
        for f in frames + rest where f.end > want || queue.isEmpty {
            let at = queue.firstIndex { $0.time > f.time } ?? queue.count
            queue.insert(f, at: at)
        }
        last = s.time
        lock.unlock()
        return true
    }

    /// The time of the sample decoded last.
    private var last = -1.0
    private let first: Double

    /// Whether what is wanted lies before what is being decoded (a seek back, or the loop's start).
    private func needsJump(_ next: Int) -> Bool {
        guard next > 0, next <= index.samples.count else { return false }
        if let s = shown, s.time <= want + 0.002 { return false }
        if let q = queue.first, q.time <= want + 0.002 { return false }
        return min(last, queue.first?.time ?? last) > max(want, first) + 0.05
    }

    private func decode(_ i: Int, output: Bool) -> [Frame] {
        let s = index.samples[i]
        guard s.size > 0 else { return [] }
        let p = data.bytes.assumingMemoryBound(to: UInt8.self) + s.offset
        do {
            let f = try decoder.decode(p, s, output: output)
            failures = 0
            return f
        } catch {
            failures += 1
            return []
        }
    }
}

protocol PictureDecoder: AnyObject {
    /// Pictures may come later than their sample (B frames).
    func decode(_ p: UnsafePointer<UInt8>, _ s: Mp4Index.Sample, output: Bool) throws -> [VideoTrack.Frame]
    func drain() -> [VideoTrack.Frame]
    func reset()
}

private struct Damaged: Error {}

/// VP9 with libvpx: the pictures of KT4.
private final class Vp9Decoder: PictureDecoder {
    private let d: OpaquePointer
    private let config: Data
    private var pool: CVPixelBufferPool?
    private var poolSize = (0, 0), poolFull = false

    init?(_ config: Data) {
        guard let d = snail_vp9_open(Int32(min(4, max(2, ProcessInfo.processInfo.activeProcessorCount)))) else { return nil }
        self.d = d
        self.config = config
    }

    deinit { snail_vp9_close(d) }
    func reset() {}  // a key frame starts anew
    func drain() -> [VideoTrack.Frame] { [] }

    func decode(_ p: UnsafePointer<UInt8>, _ s: Mp4Index.Sample, output: Bool) throws -> [VideoTrack.Frame] {
        let r = snail_vp9_decode(d, p, s.size)
        if r < 0 { throw Damaged() }
        guard r > 0, output else { return [] }
        var w: Int32 = 0, h: Int32 = 0, matrix: Int32 = 0, full: Int32 = 0
        snail_vp9_size(d, &w, &h)
        snail_vp9_color(d, &matrix, &full)
        if matrix == 0, config.count >= 10 {  // what the file says: vpcC
            matrix = [1: 2, 5: 1, 6: 1, 9: 3][Int(config[config.startIndex + 9])] ?? 0
        }
        if matrix == 0 { matrix = h >= 720 ? 2 : 1 }
        guard let b = buffer(Int(w), Int(h), full != 0) else { throw Damaged() }
        CVPixelBufferLockBaseAddress(b, [])
        snail_vp9_copy(d, CVPixelBufferGetBaseAddressOfPlane(b, 0)!.assumingMemoryBound(to: UInt8.self), CVPixelBufferGetBytesPerRowOfPlane(b, 0),
                       CVPixelBufferGetBaseAddressOfPlane(b, 1)!.assumingMemoryBound(to: UInt8.self), CVPixelBufferGetBytesPerRowOfPlane(b, 1))
        CVPixelBufferUnlockBaseAddress(b, [])
        let (m, prim, tr): (CFString, CFString, CFString) = switch matrix {
        case 1: (kCVImageBufferYCbCrMatrix_ITU_R_601_4, kCVImageBufferColorPrimaries_SMPTE_C, kCVImageBufferTransferFunction_ITU_R_709_2)
        case 3: (kCVImageBufferYCbCrMatrix_ITU_R_2020, kCVImageBufferColorPrimaries_ITU_R_2020, kCVImageBufferTransferFunction_ITU_R_709_2)
        default: (kCVImageBufferYCbCrMatrix_ITU_R_709_2, kCVImageBufferColorPrimaries_ITU_R_709_2, kCVImageBufferTransferFunction_ITU_R_709_2)
        }
        CVBufferSetAttachment(b, kCVImageBufferYCbCrMatrixKey, m, .shouldPropagate)
        CVBufferSetAttachment(b, kCVImageBufferColorPrimariesKey, prim, .shouldPropagate)
        CVBufferSetAttachment(b, kCVImageBufferTransferFunctionKey, tr, .shouldPropagate)
        return [.init(time: s.time, end: s.time + s.duration, picture: b)]
    }

    private func buffer(_ w: Int, _ h: Int, _ full: Bool) -> CVPixelBuffer? {
        if pool == nil || poolSize != (w, h) || poolFull != full {
            let a: [CFString: Any] = [
                kCVPixelBufferPixelFormatTypeKey: full ? kCVPixelFormatType_420YpCbCr8BiPlanarFullRange : kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange,
                kCVPixelBufferWidthKey: w, kCVPixelBufferHeightKey: h, kCVPixelBufferIOSurfacePropertiesKey: [:] as CFDictionary,
            ]
            pool = nil
            CVPixelBufferPoolCreate(nil, nil, a as CFDictionary, &pool)
            (poolSize, poolFull) = ((w, h), full)
        }
        var b: CVPixelBuffer?
        if let pool { CVPixelBufferPoolCreatePixelBuffer(nil, pool, &b) }
        return b
    }
}

/// H.264 and HEVC with the system's decoder.
private final class SystemDecoder: PictureDecoder {
    private let format: CMFormatDescription
    private var session: VTDecompressionSession?
    private let lock = NSLock()
    private var out: [VideoTrack.Frame] = []

    init?(_ i: Mp4Index) {
        let hevc = i.codec.hasPrefix("h")
        guard !i.config.isEmpty else { return nil }
        let atoms = [hevc ? "hvcC" : "avcC": i.config as CFData] as CFDictionary
        var f: CMFormatDescription?
        CMVideoFormatDescriptionCreate(
            allocator: nil, codecType: hevc ? kCMVideoCodecType_HEVC : kCMVideoCodecType_H264, width: Int32(i.width), height: Int32(i.height),
            extensions: [kCMFormatDescriptionExtension_SampleDescriptionExtensionAtoms: atoms] as CFDictionary, formatDescriptionOut: &f)
        guard let f else { return nil }
        format = f
        guard make() else { return nil }
    }

    deinit { if let session { VTDecompressionSessionInvalidate(session) } }

    private func make() -> Bool {
        if let session { VTDecompressionSessionInvalidate(session) }
        session = nil
        let a = [kCVPixelBufferPixelFormatTypeKey: kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange, kCVPixelBufferIOSurfacePropertiesKey: [:] as CFDictionary] as [CFString: Any]
        return VTDecompressionSessionCreate(allocator: nil, formatDescription: format, decoderSpecification: nil, imageBufferAttributes: a as CFDictionary, outputCallback: nil, decompressionSessionOut: &session) == noErr
    }

    func decode(_ p: UnsafePointer<UInt8>, _ s: Mp4Index.Sample, output: Bool) throws -> [VideoTrack.Frame] {
        var block: CMBlockBuffer?
        guard CMBlockBufferCreateWithMemoryBlock(allocator: nil, memoryBlock: nil, blockLength: s.size, blockAllocator: nil, customBlockSource: nil, offsetToData: 0, dataLength: s.size, flags: kCMBlockBufferAssureMemoryNowFlag, blockBufferOut: &block) == noErr,
              let block, CMBlockBufferReplaceDataBytes(with: p, blockBuffer: block, offsetIntoDestination: 0, dataLength: s.size) == noErr else { throw Damaged() }
        var timing = CMSampleTimingInfo(duration: CMTime(seconds: s.duration, preferredTimescale: 90000), presentationTimeStamp: CMTime(seconds: s.time, preferredTimescale: 90000), decodeTimeStamp: .invalid)
        var size = s.size
        var sample: CMSampleBuffer?
        guard CMSampleBufferCreateReady(allocator: nil, dataBuffer: block, formatDescription: format, sampleCount: 1, sampleTimingEntryCount: 1, sampleTimingArray: &timing, sampleSizeEntryCount: 1, sampleSizeArray: &size, sampleBufferOut: &sample) == noErr, let sample else { throw Damaged() }
        for attempt in 0..<2 {
            guard let session else { throw Damaged() }
            let (time, end) = (s.time, s.time + s.duration)
            let r = VTDecompressionSessionDecodeFrame(session, sampleBuffer: sample, flags: output ? [] : ._DoNotOutputFrame, infoFlagsOut: nil) { [weak self] status, _, image, _, _ in
                guard status == noErr, let image, let self else { return }
                lock.lock()
                out.append(.init(time: time, end: end, picture: image))
                lock.unlock()
            }
            if r == noErr { break }
            // The system takes the decoder away while the app is in the background.
            guard attempt == 0, r == kVTInvalidSessionErr, make() else { throw Damaged() }
        }
        return take()
    }

    private func take() -> [VideoTrack.Frame] {
        lock.lock()
        defer { lock.unlock() }
        let o = out.sorted { $0.time < $1.time }
        out = []
        return o
    }

    func drain() -> [VideoTrack.Frame] {
        if let session {
            VTDecompressionSessionFinishDelayedFrames(session)
            VTDecompressionSessionWaitForAsynchronousFrames(session)
        }
        return take()
    }

    func reset() { _ = drain() }
}
