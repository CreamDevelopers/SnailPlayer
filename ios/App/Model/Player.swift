import AVFoundation
import MediaPlayer
import SnailCore
import SwiftUI

/// What plays, and everything done to it.
@MainActor
final class Player: ObservableObject {
    @Published private(set) var queue = PlayQueue()
    @Published private(set) var current: Track?
    @Published private(set) var playing = false
    @Published private(set) var details = SongDetails()
    @Published private(set) var hill: [Float] = []
    @Published private(set) var art: UIImage?
    @Published private(set) var backdrop: UIImage?
    @Published private(set) var palette = Palette.plain
    @Published private(set) var video: VideoTrack?
    @Published private(set) var lyricIndex: Int?
    @Published private(set) var secondLine: String?
    @Published var message: String?

    // ---- sound
    @Published var speed = 1.0 { didSet { if speed != oldValue { applySpeed() } } }
    @Published var keepPitch = UserDefaults.standard.bool(forKey: "keepPitch") {
        didSet {
            UserDefaults.standard.set(keepPitch, forKey: "keepPitch")
            applySpeed()
        }
    }
    @Published var vocal: Float = 1 { didSet { if vocal != oldValue { applyVolumes() } } }
    @Published var accompaniment: Float = 1 { didSet { if accompaniment != oldValue { applyVolumes() } } }
    @Published var eqOn = UserDefaults.standard.bool(forKey: "eqOn") { didSet { applyEq() } }
    @Published var eq = (UserDefaults.standard.array(forKey: "eq") as? [Float]).flatMap { $0.count == 10 ? $0 : nil } ?? [Float](repeating: 0, count: 10) { didSet { applyEq() } }
    /// Which of the song's own loops is on.
    @Published private(set) var songLoop: Int?
    @Published private(set) var markA: Double?
    @Published private(set) var markB: Double?

    enum Sleep: Equatable { case at(Date), endOfSong }
    @Published private(set) var sleep: Sleep?

    nonisolated static let bands: [Float] = [31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000]

    let library: Library
    private let core = AudioCore()
    private var token = 0
    private var counter = 0
    private var prepared: (token: Int, entry: PlayQueue.Entry)?
    private var failures = 0
    private var loading: Task<Void, Never>?
    private var ticking: Task<Void, Never>?
    private var saved = Date.distantPast
    private var resumeAfterInterruption = false

    init(library: Library) {
        self.library = library
        for (i, f) in Self.bands.enumerated() {
            let b = core.eq.bands[i]
            b.filterType = .parametric
            b.frequency = f
            b.bandwidth = 1
            b.bypass = false
        }
        applyEq()
        core.onStart = { [weak self] t in MainActor.assumeIsolated { self?.started(t) } }
        core.onEnd = { [weak self] t in MainActor.assumeIsolated { self?.ended(t) } }
        core.onError = { [weak self] t, e in MainActor.assumeIsolated { self?.failed(t, e) } }
        library.onRemoved = { [weak self] in self?.removed($0) }
        watchSession()
        commands()
    }

    // ================================================================ playing

    /// Seconds in the song, for drawing.
    var time: Double {
        let p = core.position()
        return p.token == token ? p.time : 0
    }

    var duration: Double { current?.duration ?? 0 }
    var level: (all: Float, low: Float) { playing ? core.level() : (0, 0) }

    func play(_ tracks: [Track], from start: Int) {
        queue.set(tracks.map(\.id), startAt: start)
        failures = 0
        load(at: 0, play: true)
    }

    func shuffle(_ tracks: [Track]) {
        guard !tracks.isEmpty else { return }
        queue.setShuffle(true)
        play(tracks, from: Int.random(in: tracks.indices))
    }

    private func newToken() -> Int {
        counter += 1
        return counter
    }

    private func song(_ t: Track, _ token: Int, _ d: SongDetails?) -> AudioCore.Song {
        .init(token: token, url: t.url, gain: d?.gain ?? 1, vocalGain: d?.vocalGain ?? 1, accompanimentGain: d?.accompanimentGain ?? 1)
    }

    /// Starts the queue's current song.
    private func load(at time: Double, play: Bool) {
        guard let entry = queue.current else {
            stop()
            return
        }
        guard let t = library.byID[entry.track] else {
            queue.removeTracks([entry.track])
            load(at: 0, play: play)
            return
        }
        token = newToken()
        prepared = nil
        let mine = token
        // Quiet until its loudness is known; that takes a moment only.
        loading?.cancel()
        show(t)
        loading = Task {
            let d = await Task.detached(priority: .userInitiated) { await SongReader.details(t.url) }.value
            guard mine == token, !Task.isCancelled else { return }
            core.load(song(t, mine, d), at: time, loop: nil, stems: wantsStems)
            details = d
            if play { resume() } else { pause() }
            await prepareNext()
            nowPlaying()
        }
    }

    /// Everything on the screen that belongs to a song.
    private func show(_ t: Track) {
        let same = current?.id == t.id
        current = t
        (songLoop, markA, markB) = (nil, nil, nil)
        (lyricIndex, secondLine) = (nil, nil)
        if same { return }
        details = SongDetails()
        hill = []
        video?.close()
        video = nil
        if t.hasVideo {
            Task {
                let v = await Task.detached(priority: .userInitiated) { VideoTrack.open(t.url) }.value
                guard current?.id == t.id, video == nil else { return }
                v?.start()
                video = v
            }
        }
        Task {
            let i = await ArtStore.shared.image(t)
            let (b, p) = await Task.detached { (ArtStore.blurred(i), Palette(i)) }.value
            guard current?.id == t.id else { return }
            art = i
            withAnimation(.easeInOut(duration: 0.8)) {
                backdrop = b
                palette = p
            }
            nowPlaying()
        }
        Task {
            let h = await HillStore.hill(t)
            guard current?.id == t.id else { return }
            withAnimation(.easeOut(duration: 0.7)) { hill = h }
        }
    }

    private func prepareNext() async {
        let entry = sleep == .endOfSong ? nil : queue.peek(auto: true)
        if let p = prepared, p.entry.id == entry?.id { return }
        guard let entry, let t = library.byID[entry.track] else {
            prepared = nil
            core.setNext(nil, loop: nil)
            return
        }
        let mine = token, next = newToken()
        prepared = (next, entry)
        let d = await Task.detached { await SongReader.details(t.url) }.value
        guard mine == token, prepared?.token == next else { return }
        core.setNext(song(t, next, d), loop: nil)
    }

    private func queueChanged() {
        Task { await prepareNext() }
        save()
    }

    private func started(_ t: Int) {
        failures = 0
        guard t != token, let p = prepared, p.token == t, let track = library.byID[p.entry.track] else { return }
        // Went on to the next song by itself.
        token = t
        prepared = nil
        queue.jump(to: p.entry.id)
        show(track)
        loading?.cancel()
        loading = Task {
            let d = await Task.detached(priority: .userInitiated) { await SongReader.details(track.url) }.value
            guard t == token, !Task.isCancelled else { return }
            details = d
            await prepareNext()
            nowPlaying()
        }
        save()
    }

    private func ended(_ t: Int) {
        guard t == token else { return }
        if sleep == .endOfSong {
            sleep = nil
            if queue.nextIndex(auto: false) != nil { queue.advance(auto: false) }
        }
        load(at: 0, play: false)
    }

    private func failed(_ t: Int, _ e: Error) {
        guard t == token || t == prepared?.token else { return }
        if t == prepared?.token, let p = prepared {
            queue.jump(to: p.entry.id)
        }
        let name = queue.current.flatMap { library.byID[$0.track]?.title } ?? ""
        message = "「\(name)」を再生できません。\(e.localizedDescription)"
        failures += 1
        if playing, failures < queue.items.count, queue.nextIndex(auto: false) != nil {
            queue.advance(auto: false)
            load(at: 0, play: true)
        } else {
            if let c = queue.current, let track = library.byID[c.track] {
                token = t
                show(track)
            }
            pause()
        }
    }

    func toggle() { playing ? pause() : resume() }

    func resume() {
        guard current != nil else { return }
        do {
            try AVAudioSession.sharedInstance().setCategory(.playback, mode: .default)
            try AVAudioSession.sharedInstance().setActive(true)
            if !core.engine.isRunning { try core.engine.start() }
        } catch {
            message = "音を出せません。ほかのアプリの通話などを終えてから、もう一度押してください"
            pause()
            return
        }
        core.engine.mainMixerNode.outputVolume = 1
        core.setLatency(AVAudioSession.sharedInstance().outputLatency)
        core.setPlaying(true)
        playing = true
        nowPlaying()
        tick()
    }

    func pause() {
        core.setPlaying(false)
        playing = false
        nowPlaying()
        save()
        Task {
            // Once it has faded out, the audio hardware can rest.
            try? await Task.sleep(for: .milliseconds(400))
            if !playing { core.engine.pause() }
        }
    }

    private func stop() {
        loading?.cancel()
        core.unload()
        token = 0
        prepared = nil
        video?.close()
        video = nil
        current = nil
        details = SongDetails()
        (hill, art, backdrop, palette) = ([], nil, nil, .plain)
        (lyricIndex, secondLine) = (nil, nil)
        pause()
        MPNowPlayingInfoCenter.default().nowPlayingInfo = nil
    }

    func next() {
        guard queue.nextIndex(auto: false) != nil else { return }
        queue.advance(auto: false)
        failures = 0
        load(at: 0, play: playing)
    }

    func previous() {
        if time > 3 {
            seek(0)
            return
        }
        queue.back()
        load(at: 0, play: playing)
    }

    func seek(_ t: Double) {
        guard current != nil else { return }
        let to = max(0, duration > 0 ? min(t, duration) : t)
        // Out of a loop when going beyond it.
        if let l = loop, to < l.start - 0.01 && markB != nil || (l.end > 0 && to > l.end) { clearLoops() }
        core.seek(to, token: token)
        updateLyric(to)
        nowPlaying(at: to)
        save()
    }

    // ================================================================ the queue

    func jump(_ id: UUID) {
        guard queue.jump(to: id) != nil else { return }
        load(at: 0, play: true)
    }

    func playNext(_ t: [Track]) { insert { $0.playNext(t.map(\.id)) } }
    func append(_ t: [Track]) { insert { $0.append(t.map(\.id)) } }

    private func insert(_ work: (inout PlayQueue) -> Void) {
        let empty = queue.current == nil
        work(&queue)
        if empty { load(at: 0, play: true) } else { queueChanged() }
    }

    func move(from: IndexSet, to: Int) {
        queue.move(from: from, to: to)
        queueChanged()
    }

    func remove(_ ids: Set<UUID>) {
        queue.remove(ids)
        queueChanged()
    }

    func toggleShuffle() {
        queue.setShuffle(!queue.shuffled)
        queueChanged()
    }

    func nextRepeat() {
        queue.repeatMode = RepeatMode(rawValue: (queue.repeatMode.rawValue + 1) % 3)!
        queueChanged()
    }

    private func removed(_ gone: Set<String>) {
        guard queue.items.contains(where: { gone.contains($0.track) }) else { return }
        let lost = current.map { gone.contains($0.id) } ?? false
        queue.removeTracks(gone)
        if lost { load(at: 0, play: false) } else { queueChanged() }
    }

    // ================================================================ loops

    private var loop: LoopPoints? {
        if let markA, let markB { return .init(start: markA, end: markB) }
        return songLoop.map { details.loops[$0] }
    }

    func setSongLoop(_ i: Int?) {
        songLoop = i.flatMap { details.loops.indices.contains($0) ? $0 : nil }
        (markA, markB) = (nil, nil)
        core.setLoop(loop, token: token)
    }

    func setMarkA() {
        songLoop = nil
        markA = time
        markB = nil
        core.setLoop(nil, token: token)
    }

    func setMarkB() {
        guard let a = markA else { return }
        let b = time
        guard b - a >= 0.2 else {
            message = "Bは、Aより後ろに置いてください"
            return
        }
        markB = b
        core.setLoop(loop, token: token)
    }

    func clearLoops() {
        (markA, markB, songLoop) = (nil, nil, nil)
        core.setLoop(nil, token: token)
    }

    // ================================================================ sound

    private func applySpeed() {
        core.setSpeed(speed, keepPitch: keepPitch)
        nowPlaying()
    }

    private var wantsStems: Bool { vocal != 1 || accompaniment != 1 }

    private func applyVolumes() {
        core.setVolumes(vocal: vocal, accompaniment: accompaniment)
        core.setStems(wantsStems)
    }

    private func applyEq() {
        UserDefaults.standard.set(eqOn, forKey: "eqOn")
        UserDefaults.standard.set(eq, forKey: "eq")
        for (i, g) in eq.enumerated() { core.eq.bands[i].gain = g }
        // Room for what is raised, so that nothing clips.
        core.eq.globalGain = -max(0, eq.max() ?? 0)
        core.eq.bypass = !eqOn
    }

    func setSleep(_ s: Sleep?) {
        sleep = s
        core.engine.mainMixerNode.outputVolume = 1
        queueChanged()
    }

    // ================================================================ while it plays

    private func tick() {
        guard ticking == nil else { return }
        ticking = Task {
            while !Task.isCancelled, playing {
                updateLyric(time)
                if case .at(let d) = sleep {
                    let left = d.timeIntervalSinceNow
                    if left <= 0 {
                        sleep = nil
                        pause()
                    } else { core.engine.mainMixerNode.outputVolume = Float(min(1, left / 12)) }
                }
                if Date().timeIntervalSince(saved) > 10 { save() }
                try? await Task.sleep(for: .milliseconds(50))
            }
            ticking = nil
        }
    }

    private func updateLyric(_ t: Double) {
        let i = details.lyrics.index(at: t), s = details.lyrics.secondText(at: t)
        if i != lyricIndex { lyricIndex = i }
        if s != secondLine { secondLine = s }
    }

    // ================================================================ keeping the place

    private struct Place: Codable {
        var queue: PlayQueue
        var time: Double
    }

    func save() {
        saved = Date()
        guard queue.current != nil, let d = try? JSONEncoder().encode(Place(queue: queue, time: time)) else {
            UserDefaults.standard.removeObject(forKey: "place")
            return
        }
        UserDefaults.standard.set(d, forKey: "place")
    }

    func restore() {
        guard current == nil, let d = UserDefaults.standard.data(forKey: "place"), let p = try? JSONDecoder().decode(Place.self, from: d) else { return }
        queue = p.queue
        queue.removeTracks(Set(queue.items.map(\.track)).filter { library.byID[$0] == nil })
        if queue.current != nil { load(at: queue.current?.id == p.queue.current?.id ? p.time : 0, play: false) }
    }

    // ================================================================ the system

    private func watchSession() {
        let c = NotificationCenter.default
        func on(_ n: Notification.Name, _ object: Any? = nil, _ work: @escaping @MainActor (Player, [AnyHashable: Any]) -> Void) {
            c.addObserver(forName: n, object: object, queue: .main) { [weak self] note in
                let info = note.userInfo ?? [:]
                MainActor.assumeIsolated { if let self { work(self, info) } }
            }
        }
        on(AVAudioSession.interruptionNotification) { me, i in
            switch (i[AVAudioSessionInterruptionTypeKey] as? UInt).flatMap(AVAudioSession.InterruptionType.init) {
            case .began:
                me.resumeAfterInterruption = me.playing
                if me.playing { me.pause() }
            case .ended:
                let o = AVAudioSession.InterruptionOptions(rawValue: i[AVAudioSessionInterruptionOptionKey] as? UInt ?? 0)
                if me.resumeAfterInterruption, o.contains(.shouldResume) { me.resume() }
                me.resumeAfterInterruption = false
            default: break
            }
        }
        on(AVAudioSession.routeChangeNotification) { me, i in
            me.core.setLatency(AVAudioSession.sharedInstance().outputLatency)
            // Headphones pulled out: silence, not the speaker.
            if (i[AVAudioSessionRouteChangeReasonKey] as? UInt).flatMap(AVAudioSession.RouteChangeReason.init) == .oldDeviceUnavailable, me.playing { me.pause() }
        }
        on(.AVAudioEngineConfigurationChange, core.engine) { me, _ in
            me.core.reconnect()
            if me.playing { me.resume() }
        }
        on(AVAudioSession.mediaServicesWereResetNotification) { me, _ in
            me.core.reconnect()
            if me.playing { me.resume() }
        }
        on(UIApplication.didEnterBackgroundNotification) { me, _ in me.save() }
    }

    private func commands() {
        let c = MPRemoteCommandCenter.shared()
        func on(_ m: MPRemoteCommand, _ work: @escaping @MainActor (Player, MPRemoteCommandEvent) -> Void) {
            m.addTarget { [weak self] e in
                MainActor.assumeIsolated {
                    guard let self, self.current != nil else { return .noSuchContent }
                    work(self, e)
                    return .success
                }
            }
        }
        on(c.playCommand) { me, _ in me.resume() }
        on(c.pauseCommand) { me, _ in me.pause() }
        on(c.togglePlayPauseCommand) { me, _ in me.toggle() }
        on(c.nextTrackCommand) { me, _ in me.next() }
        on(c.previousTrackCommand) { me, _ in me.previous() }
        on(c.changePlaybackPositionCommand) { me, e in if let e = e as? MPChangePlaybackPositionCommandEvent { me.seek(e.positionTime) } }
    }

    private func nowPlaying(at t: Double? = nil) {
        guard let current else { return }
        var i: [String: Any] = [
            MPMediaItemPropertyTitle: current.title, MPMediaItemPropertyArtist: current.artist, MPMediaItemPropertyAlbumTitle: current.album,
            MPMediaItemPropertyPlaybackDuration: current.duration, MPNowPlayingInfoPropertyElapsedPlaybackTime: t ?? time,
            MPNowPlayingInfoPropertyPlaybackRate: playing ? speed : 0, MPNowPlayingInfoPropertyDefaultPlaybackRate: 1,
        ]
        if let art { i[MPMediaItemPropertyArtwork] = Self.artwork(art) }
        MPNowPlayingInfoCenter.default().nowPlayingInfo = i
    }

    /// Outside the main actor: the system asks for the picture on a thread of its own.
    private nonisolated static func artwork(_ i: UIImage) -> MPMediaItemArtwork { MPMediaItemArtwork(boundsSize: i.size) { _ in i } }
}

/// The hills of the songs, worked out once.
enum HillStore {
    private static let folder = URL.cachesDirectory.appending(path: "hill")

    static func hill(_ t: Track) async -> [Float] {
        await Task.detached(priority: .utility) {
            let name = "\(t.id.replacingOccurrences(of: "/", with: "_").prefix(80))-\(t.size)-\(Int(t.modified.timeIntervalSince1970))"
            let file = folder.appending(path: name)
            if let d = try? Data(contentsOf: file), d.count == 180 { return d.map { Float($0) / 255 } }
            guard let s = try? SoundFile.open(t.url) else { return [] }
            var b = HillBuilder(length: s.length > 0 ? s.length : Int64(t.duration * s.sampleRate))
            let buf = UnsafeMutablePointer<Float>.allocate(capacity: 8192 * s.channels)
            defer { buf.deallocate() }
            var at: Int64 = 0
            while let n = try? s.read(buf, 8192), n > 0 {
                b.add(buf, frames: n, channels: s.channels, at: at)
                at += Int64(n)
            }
            let h = b.finish()
            try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
            try? Data(h.map { UInt8(max(0, min(255, $0 * 255))) }).write(to: file, options: .atomic)
            return h
        }.value
    }
}
