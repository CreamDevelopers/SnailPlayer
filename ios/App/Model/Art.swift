import CryptoKit
import SwiftUI
import UIKit

/// Covers, kept small on disk; the system may throw them away and they are read again.
final class ArtStore: @unchecked Sendable {
    static let shared = ArtStore()
    private let large = NSCache<NSString, UIImage>(), small = NSCache<NSString, UIImage>()
    private let folder = URL.cachesDirectory.appending(path: "art")

    private init() {
        large.countLimit = 6
        small.countLimit = 400
        try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
    }

    private func key(_ t: Track) -> String {
        SHA256.hash(data: Data("\(t.id)|\(t.size)|\(t.modified.timeIntervalSince1970)".utf8)).prefix(12).map { String(format: "%02x", $0) }.joined()
    }

    func cachedSmall(_ t: Track) -> UIImage? { small.object(forKey: key(t) as NSString) }

    func image(_ t: Track, small wantSmall: Bool = false) async -> UIImage {
        let k = key(t)
        if let i = (wantSmall ? small : large).object(forKey: k as NSString) { return i }
        return await Task.detached(priority: wantSmall ? .utility : .userInitiated) { [self] in
            let file = folder.appending(path: k + ".jpg")
            var image = UIImage(contentsOfFile: file.path)
            if image == nil {
                let full = await SongReader.picture(t.url) ?? Self.painted(t.title + t.artist)
                image = Self.fit(full, 1000)
                try? image!.jpegData(compressionQuality: 0.86)?.write(to: file, options: .atomic)
            }
            if wantSmall {
                let s = Self.square(image!, 132)
                small.setObject(s, forKey: k as NSString)
                return s
            }
            let i = image!.preparingForDisplay() ?? image!
            large.setObject(i, forKey: k as NSString)
            return i
        }.value
    }

    private static func draw(_ size: CGSize, _ body: (CGContext) -> Void) -> UIImage {
        let f = UIGraphicsImageRendererFormat()
        f.scale = 1
        f.opaque = true
        return UIGraphicsImageRenderer(size: size, format: f).image { body($0.cgContext) }
    }

    private static func fit(_ i: UIImage, _ side: CGFloat) -> UIImage {
        let s = min(1, side / max(i.size.width, i.size.height, 1))
        let size = CGSize(width: max(1, (i.size.width * s).rounded()), height: max(1, (i.size.height * s).rounded()))
        return draw(size) { _ in i.draw(in: CGRect(origin: .zero, size: size)) }
    }

    private static func square(_ i: UIImage, _ side: CGFloat) -> UIImage {
        let s = side / max(1, min(i.size.width, i.size.height))
        let w = i.size.width * s, h = i.size.height * s
        return draw(CGSize(width: side, height: side)) { _ in i.draw(in: CGRect(x: (side - w) / 2, y: (side - h) / 2, width: w, height: h)) }
    }

    /// An evening over water for songs without a picture; every song has its own hour.
    static func painted(_ name: String) -> UIImage {
        let b = Array(SHA256.hash(data: Data(name.utf8)))
        let u = { (i: Int) in CGFloat(b[i]) / 255 }
        let hue = u(0)
        func c(_ h: CGFloat, _ s: CGFloat, _ v: CGFloat) -> CGColor { UIColor(hue: h.truncatingRemainder(dividingBy: 1), saturation: s, brightness: v, alpha: 1).cgColor }
        let side: CGFloat = 800, horizon = side * (0.62 + 0.18 * u(1))
        return draw(CGSize(width: side, height: side)) { g in
            func sky(_ colors: [CGColor], _ from: CGFloat, _ to: CGFloat) {
                g.saveGState()
                g.clip(to: CGRect(x: 0, y: from, width: side, height: to - from))
                g.drawLinearGradient(CGGradient(colorsSpace: nil, colors: colors as CFArray, locations: nil)!, start: CGPoint(x: 0, y: from), end: CGPoint(x: 0, y: to), options: [])
                g.restoreGState()
            }
            sky([c(hue + 0.92, 0.55, 0.32), c(hue + 0.96, 0.6, 0.62), c(hue + 0.04, 0.55, 0.95)], 0, horizon)
            sky([c(hue + 0.96, 0.6, 0.45), c(hue + 0.88, 0.6, 0.18)], horizon, side)
            let r = side * (0.07 + 0.05 * u(2)), x = side * (0.25 + 0.5 * u(3)), y = horizon - r * (0.2 + 1.8 * u(4))
            g.saveGState()
            g.clip(to: CGRect(x: 0, y: 0, width: side, height: horizon))
            g.setFillColor(c(hue + 0.08, 0.22, 1))
            g.fillEllipse(in: CGRect(x: x - r, y: y - r, width: r * 2, height: r * 2))
            g.restoreGState()
            g.setFillColor(c(hue + 0.08, 0.25, 1).copy(alpha: 0.5)!)
            for i in 0..<7 {
                let w = r * (1.8 - CGFloat(i) * 0.22) * (0.7 + 0.3 * u(5 + i))
                g.fill(CGRect(x: x - w / 2 + (u(12 + i) - 0.5) * 16, y: horizon + 10 + CGFloat(i * i) * 3.4 + CGFloat(i) * 8, width: w, height: 3.5))
            }
        }
    }

    static func blurred(_ i: UIImage) -> UIImage {
        // Small and soft: scaling it up does the rest.
        let tiny = square(i, 28)
        guard let c = CIImage(image: tiny) else { return tiny }
        let out = c.clampedToExtent().applyingGaussianBlur(sigma: 2.6).cropped(to: c.extent)
        return CIContext().createCGImage(out, from: out.extent).map { UIImage(cgImage: $0) } ?? tiny
    }
}

/// Colours taken from a cover.
struct Palette: Equatable {
    var accent = Color(red: 0.914, green: 0.333, blue: 0.184)
    var glow = Color(red: 0.55, green: 0.35, blue: 0.32)
    var ground = Color(red: 0.137, green: 0.149, blue: 0.176)

    static let plain = Palette()

    init() {}

    init(_ image: UIImage) {
        self.init()
        let n = 20
        var px = [UInt8](repeating: 0, count: n * n * 4)
        guard let cg = image.cgImage, let c = CGContext(data: &px, width: n, height: n, bitsPerComponent: 8, bytesPerRow: n * 4, space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return }
        c.interpolationQuality = .medium
        c.draw(cg, in: CGRect(x: 0, y: 0, width: n, height: n))
        // By hue: the one with the most vivid pixels leads.
        var bins = [(w: Double, r: Double, g: Double, b: Double)](repeating: (0, 0, 0, 0), count: 12)
        var mean = (0.0, 0.0, 0.0)
        for i in 0..<n * n {
            let (r, g, b) = (Double(px[i * 4]) / 255, Double(px[i * 4 + 1]) / 255, Double(px[i * 4 + 2]) / 255)
            mean = (mean.0 + r, mean.1 + g, mean.2 + b)
            var h: CGFloat = 0, s: CGFloat = 0, v: CGFloat = 0
            UIColor(red: r, green: g, blue: b, alpha: 1).getHue(&h, saturation: &s, brightness: &v, alpha: nil)
            let w = Double(s * s * v) + 1e-4
            let k = min(11, Int(h * 12))
            bins[k] = (bins[k].w + w, bins[k].r + r * w, bins[k].g + g * w, bins[k].b + b * w)
        }
        let top = bins.max { $0.w < $1.w }!
        func color(_ r: Double, _ g: Double, _ b: Double, _ f: (CGFloat, CGFloat) -> (CGFloat, CGFloat)) -> Color {
            var h: CGFloat = 0, s: CGFloat = 0, v: CGFloat = 0
            UIColor(red: r, green: g, blue: b, alpha: 1).getHue(&h, saturation: &s, brightness: &v, alpha: nil)
            let (s2, v2) = f(s, v)
            return Color(hue: h, saturation: s2, brightness: v2)
        }
        let k = Double(n * n)
        if top.w > k * 0.004 { accent = color(top.r / top.w, top.g / top.w, top.b / top.w) { (min(0.72, max(0.42, $0)), max(0.92, $1)) } }
        glow = color(mean.0 / k, mean.1 / k, mean.2 / k) { (min(0.7, $0), min(0.62, max(0.3, $1))) }
        ground = color(mean.0 / k, mean.1 / k, mean.2 / k) { s, _ in (min(0.6, s), 0.13) }
    }
}
