import Foundation

public enum RepeatMode: Int, Codable, CaseIterable, Sendable { case off, all, one }

/// What plays now and next. `items` is always the order of playing; shuffling reorders what is still to come and can be
/// taken back.
public struct PlayQueue: Codable, Equatable, Sendable {
    public struct Entry: Codable, Equatable, Identifiable, Sendable {
        public let id: UUID
        public let track: String
        /// Its place before shuffling.
        var place: Double
    }

    public private(set) var items: [Entry] = []
    public private(set) var index = 0
    public private(set) var shuffled = false
    public var repeatMode = RepeatMode.off

    public init() {}

    public var current: Entry? { items.indices.contains(index) ? items[index] : nil }

    public mutating func set(_ tracks: [String], startAt start: Int) {
        items = tracks.enumerated().map { Entry(id: UUID(), track: $0.element, place: Double($0.offset)) }
        index = items.isEmpty ? 0 : max(0, min(start, items.count - 1))
        if shuffled { mix() }
    }

    /// Where the queue goes from here: by itself at a song's end (`auto`), or by the button.
    public func nextIndex(auto: Bool) -> Int? {
        guard !items.isEmpty else { return nil }
        if auto && repeatMode == .one { return index }
        if index + 1 < items.count { return index + 1 }
        return repeatMode == .off ? nil : 0
    }

    public func peek(auto: Bool) -> Entry? { nextIndex(auto: auto).map { items[$0] } }

    @discardableResult
    public mutating func advance(auto: Bool) -> Entry? {
        guard let n = nextIndex(auto: auto) else { return nil }
        index = n
        return items[n]
    }

    @discardableResult
    public mutating func back() -> Entry? {
        guard !items.isEmpty else { return nil }
        if index > 0 { index -= 1 } else if repeatMode != .off { index = items.count - 1 }
        return items[index]
    }

    @discardableResult
    public mutating func jump(to id: UUID) -> Entry? {
        guard let i = items.firstIndex(where: { $0.id == id }) else { return nil }
        index = i
        return items[i]
    }

    public mutating func playNext(_ tracks: [String]) { insert(tracks, at: items.isEmpty ? 0 : index + 1) }
    public mutating func append(_ tracks: [String]) { insert(tracks, at: items.count) }

    private mutating func insert(_ tracks: [String], at: Int) {
        // After the entry before it in the unshuffled order too.
        let base = at > 0 ? items[at - 1].place : -1
        let above = items.map(\.place).filter { $0 > base }.min() ?? base + Double(tracks.count) + 1
        let step = (above - base) / Double(tracks.count + 1)
        items.insert(contentsOf: tracks.enumerated().map { Entry(id: UUID(), track: $0.element, place: base + step * Double($0.offset + 1)) }, at: at)
    }

    /// As SwiftUI's onMove gives it.
    public mutating func move(from: IndexSet, to: Int) {
        let now = current?.id
        let moving = from.filter { items.indices.contains($0) }.map { items[$0] }
        let ids = Set(moving.map(\.id))
        let at = items.prefix(max(0, min(to, items.count))).filter { !ids.contains($0.id) }.count
        items.removeAll { ids.contains($0.id) }
        items.insert(contentsOf: moving, at: at)
        if !shuffled { renumber() }
        if let now, let i = items.firstIndex(where: { $0.id == now }) { index = i }
    }

    /// Takes songs out; the one playing stays.
    public mutating func remove(_ ids: Set<UUID>) {
        let now = current?.id
        items.removeAll { ids.contains($0.id) && $0.id != now }
        if let now, let i = items.firstIndex(where: { $0.id == now }) { index = i }
    }

    /// Takes out files that no longer exist, whatever plays.
    public mutating func removeTracks(_ gone: Set<String>) {
        let before = items.prefix(index).filter { gone.contains($0.track) }.count
        items.removeAll { gone.contains($0.track) }
        index = items.isEmpty ? 0 : max(0, min(index - before, items.count - 1))
    }

    public mutating func setShuffle(_ on: Bool) {
        guard on != shuffled else { return }
        shuffled = on
        if on { mix() } else {
            let now = current?.id
            items.sort { $0.place < $1.place }
            if let now, let i = items.firstIndex(where: { $0.id == now }) { index = i }
        }
    }

    /// The current song first, the others in any order.
    private mutating func mix() {
        guard let now = current else { return }
        items = [now] + items.filter { $0.id != now.id }.shuffled()
        index = 0
    }

    private mutating func renumber() { for i in items.indices { items[i].place = Double(i) } }
}
