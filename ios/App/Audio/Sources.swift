import AudioToolbox
import Foundation
import SnailCodecs
import SnailCore

enum PlayError: LocalizedError {
    case cannotOpen, noAudio, damaged
    var errorDescription: String? {
        switch self {
        case .cannotOpen: "ファイルを開けません"
        case .noAudio: "この形式の音は再生できません"
        case .damaged: "ファイルが壊れています"
        }
    }
}

/// KTC, the sound of KT3 and KT4.
final class KtcSource: PCMSource {
    let sampleRate: Double
    let channels: Int
    let length: Int64
    private let data: NSData  // the decoder reads from it
    private let decoder: OpaquePointer

    init?(_ data: NSData, _ range: Range<Int>) {
        let b = Bytes(data, range)
        guard b.count > 4, let d = snail_ktc_open(b.pointer, b.count) else { return nil }
        self.data = data
        decoder = d
        sampleRate = Double(snail_ktc_rate(d))
        channels = Int(snail_ktc_channels(d))
        length = Int64(snail_ktc_length(d))
    }

    deinit { snail_ktc_close(decoder) }

    func seek(_ frame: Int64) throws {
        guard snail_ktc_seek(decoder, UInt64(max(0, frame))) == 0 else { throw PlayError.damaged }
    }

    func read(_ out: UnsafeMutablePointer<Float>, _ frames: Int) throws -> Int {
        let n = snail_ktc_read(decoder, out, frames)
        guard n >= 0 else { throw PlayError.damaged }
        return Int(n)
    }
}

/// Everything iOS decodes itself: MP3, AAC, ALAC, FLAC, WAV, AIFF ..., from a file or a part of one.
final class SystemSource: PCMSource {
    let sampleRate: Double
    let channels: Int
    let length: Int64
    private var file: ExtAudioFileRef?
    private var id: AudioFileID?
    private let part: Part?

    private final class Part {
        let bytes: Bytes
        init(_ b: Bytes) { bytes = b }
    }

    convenience init(url: URL) throws {
        var f: ExtAudioFileRef?
        guard ExtAudioFileOpenURL(url as CFURL, &f) == noErr, let f else { throw PlayError.noAudio }
        try self.init(f, nil, nil)
    }

    convenience init(_ data: NSData, _ range: Range<Int>) throws {
        let part = Part(Bytes(data, range))
        var id: AudioFileID?
        let read: AudioFile_ReadProc = { user, at, want, out, got in
            let b = Unmanaged<Part>.fromOpaque(user).takeUnretainedValue().bytes
            let n = max(0, min(Int(want), b.count - Int(clamping: at)))
            if at < 0 || n == 0 {
                got.pointee = 0
                return at < 0 ? kAudioFilePositionError : noErr
            }
            memcpy(out, b.pointer + Int(at), n)
            got.pointee = UInt32(n)
            return noErr
        }
        let size: AudioFile_GetSizeProc = { Int64(Unmanaged<Part>.fromOpaque($0).takeUnretainedValue().bytes.count) }
        guard AudioFileOpenWithCallbacks(Unmanaged.passUnretained(part).toOpaque(), read, nil, size, nil, 0, &id) == noErr, let id else { throw PlayError.noAudio }
        var f: ExtAudioFileRef?
        guard ExtAudioFileWrapAudioFileID(id, false, &f) == noErr, let f else {
            AudioFileClose(id)
            throw PlayError.noAudio
        }
        try self.init(f, id, part)
    }

    private init(_ f: ExtAudioFileRef, _ id: AudioFileID?, _ part: Part?) throws {
        self.file = f
        self.id = id
        self.part = part
        var d = AudioStreamBasicDescription()
        var size = UInt32(MemoryLayout.size(ofValue: d))
        let got = ExtAudioFileGetProperty(f, kExtAudioFileProperty_FileDataFormat, &size, &d)
        // More than two channels come mixed down to two.
        let ch = d.mChannelsPerFrame == 1 ? 1 : 2
        sampleRate = d.mSampleRate
        channels = ch
        var out = AudioStreamBasicDescription(
            mSampleRate: d.mSampleRate, mFormatID: kAudioFormatLinearPCM, mFormatFlags: kAudioFormatFlagsNativeFloatPacked,
            mBytesPerPacket: UInt32(4 * ch), mFramesPerPacket: 1, mBytesPerFrame: UInt32(4 * ch), mChannelsPerFrame: UInt32(ch), mBitsPerChannel: 32, mReserved: 0)
        var frames: Int64 = 0
        var fsize = UInt32(8)
        let ok = got == noErr && d.mSampleRate > 0
            && ExtAudioFileSetProperty(f, kExtAudioFileProperty_ClientDataFormat, UInt32(MemoryLayout.size(ofValue: out)), &out) == noErr
        if ok { ExtAudioFileGetProperty(f, kExtAudioFileProperty_FileLengthFrames, &fsize, &frames) }
        length = max(0, frames)
        guard ok else { throw PlayError.noAudio }  // deinit closes the file
    }

    deinit {
        if let file { ExtAudioFileDispose(file) }
        if let id { AudioFileClose(id) }
    }

    func seek(_ frame: Int64) throws {
        guard let file, ExtAudioFileSeek(file, max(0, frame)) == noErr else { throw PlayError.damaged }
    }

    func read(_ out: UnsafeMutablePointer<Float>, _ frames: Int) throws -> Int {
        guard let file else { return 0 }
        var n = UInt32(frames)
        var list = AudioBufferList(mNumberBuffers: 1, mBuffers: AudioBuffer(mNumberChannels: UInt32(channels), mDataByteSize: UInt32(frames * channels * 4), mData: out))
        guard ExtAudioFileRead(file, &n, &list) == noErr else { throw PlayError.damaged }
        return Int(n)
    }
}

/// Vocals and accompaniment side by side: four channels.
final class StemSource: PCMSource {
    let sampleRate: Double
    let channels = 4
    let length: Int64
    private let parts: [PCMSource?]
    private var at: Int64 = 0
    private var buffer: [Float] = []

    init?(vocal: PCMSource?, accompaniment: PCMSource?) {
        guard let any = vocal ?? accompaniment, (vocal ?? any).sampleRate == (accompaniment ?? any).sampleRate else { return nil }
        parts = [vocal, accompaniment]
        sampleRate = any.sampleRate
        length = max(vocal?.length ?? 0, accompaniment?.length ?? 0)
    }

    func seek(_ frame: Int64) throws {
        at = min(max(0, frame), length)
        for p in parts { try p?.seek(min(at, p?.length ?? 0)) }
    }

    func read(_ out: UnsafeMutablePointer<Float>, _ frames: Int) throws -> Int {
        let want = Int(min(Int64(frames), length - at))
        guard want > 0 else { return 0 }
        out.update(repeating: 0, count: want * 4)
        if buffer.count < frames * 2 { buffer = [Float](repeating: 0, count: frames * 2) }
        for (i, p) in parts.enumerated() {
            guard let p else { continue }
            var done = 0
            while done < want {
                let n = try buffer.withUnsafeMutableBufferPointer { try p.read($0.baseAddress!, want - done) }
                if n <= 0 { break }  // the shorter part is silent from here
                for f in 0..<n {
                    out[(done + f) * 4 + i * 2] = buffer[f * p.channels]
                    out[(done + f) * 4 + i * 2 + 1] = buffer[f * p.channels + p.channels - 1]
                }
                done += n
            }
        }
        at += Int64(want)
        return want
    }
}

/// Opens what a file holds.
enum SoundFile {
    static func part(_ data: NSData, _ range: Range<Int>) throws -> PCMSource {
        if Bytes(data, range).text(0, 3) == "KTC" {
            guard let k = KtcSource(data, range) else { throw PlayError.damaged }
            return k
        }
        return try SystemSource(data, range)
    }

    /// The song's sound, or its two parts when `stems`.
    static func open(_ url: URL, stems: Bool = false) throws -> PCMSource {
        guard ["kt3", "kt4"].contains(url.pathExtension.lowercased()) else { return try SystemSource(url: url) }
        guard let data = try? NSData(contentsOf: url, options: .alwaysMapped) else { throw PlayError.cannotOpen }
        guard let k = Kt3File(data) else { throw PlayError.damaged }
        if stems, let s = StemSource(vocal: k.vocal.flatMap { try? part(data, $0) }, accompaniment: k.accompaniment.flatMap { try? part(data, $0) }) { return s }
        guard let main = k.mainAudio else { throw PlayError.noAudio }
        return try part(data, main)
    }
}
