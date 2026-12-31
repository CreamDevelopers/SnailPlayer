import Foundation

/// The song's loudness as a line of hills, 0..1.
public struct HillBuilder {
    private var sums: [Double]
    private var counts: [Int]
    private let length: Int64

    public init(points: Int = 180, length: Int64) {
        sums = Array(repeating: 0, count: points)
        counts = Array(repeating: 0, count: points)
        self.length = max(1, length)
    }

    public mutating func add(_ samples: UnsafePointer<Float>, frames: Int, channels: Int, at start: Int64) {
        for f in stride(from: 0, to: frames, by: 8) {
            let i = Int((start + Int64(f)) * Int64(sums.count) / length)
            guard sums.indices.contains(i) else { continue }
            var v: Float = 0
            for c in 0..<channels { v += samples[f * channels + c] }
            if v.isFinite {
                sums[i] += Double(v * v)
                counts[i] += 1
            }
        }
    }

    public func finish() -> [Float] {
        var v = zip(sums, counts).map { $1 > 0 ? ($0 / Double($1)).squareRoot() : 0 }
        for _ in 0..<2 { v = v.indices.map { (v[max(0, $0 - 1)] + 2 * v[$0] + v[min(v.count - 1, $0 + 1)]) / 4 } }
        guard let top = v.max(), top > 0 else { return v.map { _ in 0 } }
        let low = v.sorted()[v.count / 10] * 0.8
        return v.map { Float(max(0, $0 - low) / max(1e-9, top - low)) }
    }
}
