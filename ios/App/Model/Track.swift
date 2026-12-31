import AVFoundation
import CoreImage
import SnailCore
import UIKit

struct Track: Codable, Identifiable, Hashable {
    /// Its place in the Documents folder.
    var id: String
    var title: String
    var artist: String
    var album: String
    var duration: Double
    var hasVideo: Bool
    var size: Int
    var modified: Date
    var added: Date

    var url: URL { Library.folder.appending(path: id) }
    var byline: String { [artist, album].filter { !$0.isEmpty }.joined(separator: " ・ ") }
}

struct Playlist: Codable, Identifiable, Hashable {
    var id = UUID()
    var name: String
    var tracks: [String] = []
}

/// What is read from a song's file when it plays.
struct SongDetails {
    var lyrics = Lyrics()
    var timing = Timing()
    var loops: [LoopPoints] = []
    var gain: Float = 1, vocalGain: Float = 1, accompanimentGain: Float = 1
    var hasStems = false
}

enum SongReader {
    static let kinds: Set<String> = ["kt3", "kt4", "mp3", "m4a", "aac", "flac", "wav", "aif", "aiff", "aifc", "caf", "ac3", "mp4", "m4v", "mov"]
    static let films: Set<String> = ["mp4", "m4v", "mov"]

    static func isKt(_ u: URL) -> Bool { ["kt3", "kt4"].contains(u.pathExtension.lowercased()) }

    static func track(_ url: URL, id: String, size: Int, modified: Date) async -> Track {
        var t = Track(id: id, title: url.deletingPathExtension().lastPathComponent, artist: "", album: "", duration: 0, hasVideo: false, size: size, modified: modified, added: Date())
        if isKt(url) {
            guard let d = try? NSData(contentsOf: url, options: .alwaysMapped), let k = Kt3File(d) else { return t }
            if !k.title.isEmpty { t.title = k.title }
            t.artist = k.artist
            t.album = k.album
            t.hasVideo = k.isVideo
            if let s = try? SoundFile.open(url) { t.duration = Double(s.length) / s.sampleRate }
            return t
        }
        let a = AVURLAsset(url: url)
        for m in (try? await a.load(.commonMetadata)) ?? [] {
            guard let key = m.commonKey, let v = try? await m.load(.stringValue)?.trimmingCharacters(in: .whitespacesAndNewlines), !v.isEmpty else { continue }
            switch key {
            case .commonKeyTitle: t.title = v
            case .commonKeyArtist: t.artist = v
            case .commonKeyAlbumName: t.album = v
            default: break
            }
        }
        if let d = try? await a.load(.duration).seconds, d.isFinite { t.duration = d }
        if films.contains(url.pathExtension.lowercased()) { t.hasVideo = ((try? await a.loadTracks(withMediaType: .video)) ?? []).isEmpty == false }
        return t
    }

    static func details(_ url: URL) async -> SongDetails {
        var d = SongDetails()
        if isKt(url), let data = try? NSData(contentsOf: url, options: .alwaysMapped), let k = Kt3File(data) {
            d.lyrics = k.lyrics
            d.timing = k.timing
            d.loops = k.loops
            d.gain = k.gain
            d.vocalGain = k.vocalGain
            d.accompanimentGain = k.accompanimentGain
            d.hasStems = k.vocal != nil || k.accompaniment != nil
        }
        // A .lrc beside the song says more than the song itself.
        if let b = try? Data(contentsOf: url.deletingPathExtension().appendingPathExtension("lrc")) {
            let text = String(data: b, encoding: .utf8) ?? String(data: b, encoding: .shiftJIS)
            if let l = text.map({ Lyrics(lrc: $0) }), !l.isEmpty { d.lyrics = l }
        } else if !isKt(url), let text = try? await AVURLAsset(url: url).load(.lyrics), !text.isEmpty {
            d.lyrics = Lyrics(lrc: text)
        }
        return d
    }

    static func picture(_ url: URL) async -> UIImage? {
        if isKt(url) {
            guard let d = try? NSData(contentsOf: url, options: .alwaysMapped), let k = Kt3File(d) else { return nil }
            if let p = k.picture, let i = UIImage(data: Bytes(d, p).copy) { return i }
        } else {
            for m in (try? await AVURLAsset(url: url).load(.commonMetadata)) ?? [] where m.commonKey == .commonKeyArtwork {
                if let d = try? await m.load(.dataValue), let i = UIImage(data: d) { return i }
            }
        }
        // A moment of the video.
        guard let v = VideoTrack.open(url), let p = v.still(at: 12) else { return nil }
        let i = CIImage(cvPixelBuffer: p).oriented([.up, .right, .down, .left][v.turns])
        return CIContext().createCGImage(i, from: i.extent).map { UIImage(cgImage: $0) }
    }
}
