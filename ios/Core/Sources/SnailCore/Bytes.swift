import Foundation

/// Reading fixed-size values out of file data without ever leaving it: nil past the end.
public struct Bytes {
    public let data: NSData
    public let range: Range<Int>

    public init(_ data: NSData) { self.init(data, 0..<data.length) }
    public init(_ data: NSData, _ range: Range<Int>) {
        self.data = data
        self.range = range.clamped(to: 0..<data.length)
    }

    public var count: Int { range.count }
    public var pointer: UnsafePointer<UInt8> { data.bytes.assumingMemoryBound(to: UInt8.self) + range.lowerBound }

    public func slice(_ at: Int, _ n: Int) -> Bytes? {
        guard at >= 0, n >= 0, at <= count, n <= count - at else { return nil }
        return Bytes(data, range.lowerBound + at..<range.lowerBound + at + n)
    }

    /// A copy.
    public var copy: Data { Data(bytes: pointer, count: count) }

    public func little<T: FixedWidthInteger>(_ at: Int, as: T.Type = T.self) -> T? {
        guard at >= 0, at <= count - MemoryLayout<T>.size else { return nil }
        return T(littleEndian: UnsafeRawPointer(pointer).loadUnaligned(fromByteOffset: at, as: T.self))
    }

    public func big<T: FixedWidthInteger>(_ at: Int, as: T.Type = T.self) -> T? {
        guard at >= 0, at <= count - MemoryLayout<T>.size else { return nil }
        return T(bigEndian: UnsafeRawPointer(pointer).loadUnaligned(fromByteOffset: at, as: T.self))
    }

    public func text(_ at: Int, _ n: Int) -> String? {
        slice(at, n).map { String(decoding: UnsafeBufferPointer(start: $0.pointer, count: n), as: UTF8.self) }
    }
}
