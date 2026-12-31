import SnailCore
import SwiftUI

/// The songs in the app's folder, which is also open in the Files app.
@MainActor
final class Library: ObservableObject {
    nonisolated static let folder = URL.documentsDirectory

    @Published private(set) var tracks: [Track] = []
    @Published private(set) var playlists: [Playlist] = []
    @Published private(set) var favourites: Set<String> = []
    @Published private(set) var busy: String?
    @Published var message: String?
    private(set) var byID: [String: Track] = [:]
    /// Songs that went away.
    var onRemoved: ((Set<String>) -> Void)?

    private struct Saved: Codable {
        var tracks: [Track]
        var playlists: [Playlist]
        var favourites: Set<String>
    }
    private let file: URL
    private var scanning: Task<Void, Never>?
    private var again = false

    init() {
        let dir = URL.applicationSupportDirectory
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        file = dir.appending(path: "library.json")
        if let d = try? Data(contentsOf: file), let s = try? JSONDecoder().decode(Saved.self, from: d) {
            playlists = s.playlists
            favourites = s.favourites
            set(s.tracks)
        }
    }

    private func set(_ t: [Track]) {
        tracks = t.sorted { $0.title.localizedStandardCompare($1.title) == .orderedAscending }
        byID = Dictionary(t.map { ($0.id, $0) }, uniquingKeysWith: { a, _ in a })
    }

    private func save() {
        if let d = try? JSONEncoder().encode(Saved(tracks: tracks, playlists: playlists, favourites: favourites)) { try? d.write(to: file, options: .atomic) }
    }

    // ================================================================ songs

    /// Looks at the folder again. One look at a time.
    func scan() {
        if scanning != nil {
            again = true
            return
        }
        let known = byID
        scanning = Task {
            let found = await Task.detached(priority: .userInitiated) { () -> [Track] in
                var out: [Track] = []
                for (url, id, size, modified) in Self.files() {
                    if let k = known[id], k.size == size, abs(k.modified.timeIntervalSince(modified)) < 1 {
                        out.append(k)
                    } else {
                        var t = await SongReader.track(url, id: id, size: size, modified: modified)
                        if let k = known[id] { t.added = k.added }
                        out.append(t)
                    }
                }
                return out
            }.value
            let gone = Set(known.keys).subtracting(found.map(\.id))
            if found != tracks || !gone.isEmpty {
                set(found)
                save()
            }
            if !gone.isEmpty { onRemoved?(gone) }
            scanning = nil
            if again {
                again = false
                scan()
            }
        }
    }

    func waitForScan() async { while let s = scanning { await s.value } }

    private nonisolated static func files() -> [(URL, String, Int, Date)] {
        let root = folder.resolvingSymlinksInPath().path
        let keys: [URLResourceKey] = [.isRegularFileKey, .fileSizeKey, .contentModificationDateKey]
        guard let e = FileManager.default.enumerator(at: folder, includingPropertiesForKeys: keys, options: [.skipsHiddenFiles]) else { return [] }
        var out: [(URL, String, Int, Date)] = []
        while let u = e.nextObject() as? URL {
            guard SongReader.kinds.contains(u.pathExtension.lowercased()), let v = try? u.resourceValues(forKeys: Set(keys)), v.isRegularFile == true else { continue }
            let p = u.resolvingSymlinksInPath().path
            guard p.hasPrefix(root + "/") else { continue }
            out.append((u, String(p.dropFirst(root.count + 1)), v.fileSize ?? 0, v.contentModificationDate ?? .distantPast))
        }
        return out
    }

    /// Copies files (and what is in folders) into the app; returns the songs.
    @discardableResult
    func add(_ urls: [URL]) async -> [String] {
        guard !urls.isEmpty else { return [] }
        busy = "追加しています"
        defer { busy = nil }
        let (ids, failed) = await Task.detached(priority: .userInitiated) { () -> ([String], [String]) in
            var ids: [String] = [], failed: [String] = []
            for u in urls {
                let scoped = u.startAccessingSecurityScopedResource()
                defer { if scoped { u.stopAccessingSecurityScopedResource() } }
                var list = [u]
                if (try? u.resourceValues(forKeys: [.isDirectoryKey]).isDirectory) == true {
                    list = (FileManager.default.enumerator(at: u, includingPropertiesForKeys: nil, options: [.skipsHiddenFiles])?.allObjects as? [URL] ?? [])
                        .filter { SongReader.kinds.contains($0.pathExtension.lowercased()) || $0.pathExtension.lowercased() == "lrc" }
                }
                for f in list {
                    let ext = f.pathExtension.lowercased()
                    guard SongReader.kinds.contains(ext) || ext == "lrc" else {
                        failed.append(f.lastPathComponent)
                        continue
                    }
                    do {
                        let id = try Self.copy(f)
                        if ext != "lrc" { ids.append(id) }
                    } catch { failed.append(f.lastPathComponent) }
                }
            }
            return (ids, failed)
        }.value
        if !failed.isEmpty {
            message = failed.count == 1 ? "「\(failed[0])」は追加できませんでした" : "\(failed.count)個のファイルは追加できませんでした"
        }
        scan()
        await waitForScan()
        return ids.filter { byID[$0] != nil }
    }

    private nonisolated static func copy(_ from: URL) throws -> String {
        let root = folder.resolvingSymlinksInPath().path + "/"
        let path = from.resolvingSymlinksInPath().path
        if path.hasPrefix(root) { return String(path.dropFirst(root.count)) }  // already ours
        var result: Result<String, Error> = .failure(CocoaError(.fileReadUnknown))
        var e: NSError?
        NSFileCoordinator().coordinate(readingItemAt: from, options: .withoutChanges, error: &e) { u in
            result = Result {
                let fm = FileManager.default
                let size = try fm.attributesOfItem(atPath: u.path)[.size] as? Int
                let base = from.deletingPathExtension().lastPathComponent, ext = from.pathExtension
                for n in 1...999 {
                    let name = (n == 1 ? base : "\(base) \(n)") + "." + ext
                    let to = folder.appending(path: name)
                    if !fm.fileExists(atPath: to.path) {
                        // Appears only once it is complete.
                        let part = fm.temporaryDirectory.appending(path: UUID().uuidString)
                        defer { try? fm.removeItem(at: part) }
                        try fm.copyItem(at: u, to: part)
                        try fm.moveItem(at: part, to: to)
                        return name
                    }
                    if try fm.attributesOfItem(atPath: to.path)[.size] as? Int == size, fm.contentsEqual(atPath: to.path, andPath: u.path) { return name }
                }
                throw CocoaError(.fileWriteFileExists)
            }
        }
        if let e { throw e }
        return try result.get()
    }

    func delete(_ t: Track) {
        do { try FileManager.default.removeItem(at: t.url) } catch {
            message = "「\(t.title)」を削除できませんでした"
            return
        }
        try? FileManager.default.removeItem(at: t.url.deletingPathExtension().appendingPathExtension("lrc"))
        set(tracks.filter { $0.id != t.id })
        favourites.remove(t.id)
        for i in playlists.indices { playlists[i].tracks.removeAll { $0 == t.id } }
        save()
        onRemoved?([t.id])
    }

    func toggleFavourite(_ id: String) {
        if favourites.remove(id) == nil { favourites.insert(id) }
        save()
    }

    // ================================================================ playlists

    func newPlaylist(_ name: String, with: [String] = []) {
        let n = name.trimmingCharacters(in: .whitespacesAndNewlines)
        playlists.append(.init(name: n.isEmpty ? "新しいリスト" : n, tracks: with))
        save()
    }

    func change(_ id: UUID, _ work: (inout Playlist) -> Void) {
        guard let i = playlists.firstIndex(where: { $0.id == id }) else { return }
        work(&playlists[i])
        save()
    }

    func deletePlaylist(_ id: UUID) {
        playlists.removeAll { $0.id == id }
        save()
    }

    func tracks(of p: Playlist) -> [Track] { p.tracks.compactMap { byID[$0] } }
}
