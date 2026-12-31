import SnailCore
import SwiftUI

/// The songs, what comes next, the lists, and the sound.
struct PanelView: View {
    @EnvironmentObject private var library: Library
    @EnvironmentObject private var player: Player
    @Binding var importing: Bool
    let close: () -> Void
    @State private var page = Page.songs

    enum Page: String, CaseIterable { case songs = "曲", queue = "再生待ち", lists = "リスト", sound = "音" }

    var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: 0) {
                ForEach(Page.allCases, id: \.self) { p in
                    Button { page = p } label: {
                        VStack(spacing: 7) {
                            Text(p.rawValue).font(.noto(15, page == p ? 700 : 500)).foregroundStyle(.white.opacity(page == p ? 1 : 0.6)).fixedSize()
                            Rectangle().fill(page == p ? Color.vermilion : .clear).frame(height: 2)
                        }
                        .fixedSize(horizontal: true, vertical: false)
                        .padding(.horizontal, 11).padding(.top, 13)
                        .contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                    .accessibilityAddTraits(page == p ? .isSelected : [])
                    .accessibilityIdentifier("page-\(p)")
                }
                Spacer(minLength: 0)
                Tap(symbol: "xmark", label: "閉じる", size: 15, act: close).accessibilityIdentifier("close-panel")
            }
            .padding(.leading, 9).padding(.trailing, 4).padding(.top, 6)
            Rectangle().fill(.white.opacity(0.09)).frame(height: 1)
            switch page {
            case .songs: SongsPage(importing: $importing, close: close)
            case .queue: QueuePage()
            case .lists: ListsPage(close: close)
            case .sound: SoundPage()
            }
        }
        .frame(maxHeight: .infinity, alignment: .top)
        .background(Color.deep.ignoresSafeArea())
        .foregroundStyle(.white)
        .tint(.vermilion)
        .environment(\.colorScheme, .dark)
    }
}

struct SongRow: View {
    @EnvironmentObject private var player: Player
    @EnvironmentObject private var library: Library
    let track: Track
    var now: Bool? = nil

    var body: some View {
        let playing = now ?? (player.current?.id == track.id)
        HStack(spacing: 12) {
            Thumb(track: track)
            VStack(alignment: .leading, spacing: 2) {
                Text(track.title).font(.noto(15, 600)).foregroundStyle(playing ? Color.vermilion : .white).lineLimit(1)
                if !track.byline.isEmpty { Text(track.byline).font(.noto(12)).foregroundStyle(.white.opacity(0.6)).lineLimit(1) }
            }
            Spacer(minLength: 4)
            if track.hasVideo { Image(systemName: "film").font(.system(size: 11)).foregroundStyle(.white.opacity(0.45)).accessibilityLabel("映像つき") }
            if library.favourites.contains(track.id) { Image(systemName: "heart.fill").font(.system(size: 11)).foregroundStyle(Color.vermilion).accessibilityLabel("お気に入り") }
            Text(clock(track.duration)).font(.noto(12)).monospacedDigit().foregroundStyle(.white.opacity(0.5))
        }
        .contentShape(Rectangle())
        .accessibilityElement(children: .combine)
        .accessibilityAddTraits(.isButton)
    }
}

private extension View {
    func rowLook() -> some View {
        listRowBackground(Color.clear).listRowSeparator(.hidden).listRowInsets(EdgeInsets(top: 6, leading: 18, bottom: 6, trailing: 16))
    }
    func listLook() -> some View {
        listStyle(.plain).scrollContentBackground(.hidden).environment(\.defaultMinListRowHeight, 40).scrollDismissesKeyboard(.immediately)
    }
}

struct Nothing: View {
    let text: String
    var body: some View {
        Text(text).font(.noto(14)).foregroundStyle(.white.opacity(0.6)).lineSpacing(4)
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading).padding(20)
    }
}

private struct SongsPage: View {
    @EnvironmentObject private var library: Library
    @EnvironmentObject private var player: Player
    @Binding var importing: Bool
    let close: () -> Void
    @State private var text = ""
    @State private var only = Only.all
    @AppStorage("order") private var order = Order.title
    @State private var deleting: Track?

    enum Only: String, CaseIterable { case all = "すべて", favourites = "お気に入り", video = "映像つき" }
    enum Order: String, CaseIterable { case title = "曲名", artist = "アーティスト", added = "追加が新しい" }

    private var shown: [Track] {
        var t = library.tracks
        switch only {
        case .all: break
        case .favourites: t = t.filter { library.favourites.contains($0.id) }
        case .video: t = t.filter(\.hasVideo)
        }
        let words = text.split(whereSeparator: \.isWhitespace)
        if !words.isEmpty { t = t.filter { s in words.allSatisfy { w in [s.title, s.artist, s.album].contains { $0.localizedStandardContains(w) } } } }
        switch order {
        case .title: break  // the library's own
        case .artist: t.sort { ($0.artist.isEmpty ? 1 : 0, $0.artist, $0.album, $0.title) < ($1.artist.isEmpty ? 1 : 0, $1.artist, $1.album, $1.title) }
        case .added: t.sort { $0.added > $1.added }
        }
        return t
    }

    var body: some View {
        let list = shown
        VStack(spacing: 0) {
            HStack(spacing: 8) {
                HStack(spacing: 8) {
                    Image(systemName: "magnifyingglass").font(.system(size: 14)).foregroundStyle(.white.opacity(0.5))
                    TextField("", text: $text, prompt: Text("曲名、アーティスト").foregroundStyle(.white.opacity(0.45)))
                        .font(.noto(15)).autocorrectionDisabled().submitLabel(.search).accessibilityIdentifier("search")
                    if !text.isEmpty { Button { text = "" } label: { Image(systemName: "xmark.circle.fill").foregroundStyle(.white.opacity(0.5)) }.buttonStyle(.plain).accessibilityLabel("消す") }
                }
                .padding(.horizontal, 12).frame(height: 40)
                .background(.white.opacity(0.08), in: RoundedRectangle(cornerRadius: 3))
                Menu {
                    Picker("表示", selection: $only) { ForEach(Only.allCases, id: \.self) { Text($0.rawValue) } }
                    Picker("並び", selection: $order) { ForEach(Order.allCases, id: \.self) { Text($0.rawValue) } }
                } label: { Image(systemName: only == .all ? "line.3.horizontal.decrease" : "line.3.horizontal.decrease.circle.fill").font(.system(size: 18)).frame(width: 40, height: 40).contentShape(Rectangle()) }
                    .foregroundStyle(only == .all ? .white : Color.vermilion).accessibilityLabel("表示と並び")
                Button { importing = true } label: { Image(systemName: "plus").font(.system(size: 18, weight: .medium)).frame(width: 40, height: 40).contentShape(Rectangle()) }
                    .buttonStyle(.plain).accessibilityLabel("曲を追加").accessibilityIdentifier("import")
            }
            .padding(.leading, 18).padding(.trailing, 10).padding(.vertical, 10)
            if let b = library.busy {
                HStack(spacing: 8) {
                    ProgressView().controlSize(.small)
                    Text(b).font(.noto(13)).foregroundStyle(.white.opacity(0.7))
                }
                .padding(.bottom, 8)
            }
            if list.isEmpty {
                Nothing(text: library.tracks.isEmpty ? "＋を押すと「ファイル」から曲を追加できます。\n「ファイル」アプリの「SnailPlayer」フォルダに入れた曲も、ここに出ます。" : text.isEmpty ? "\(only.rawValue)の曲はありません。" : "「\(text)」は見つかりません。")
            } else {
                List(Array(list.enumerated()), id: \.element.id) { i, t in
                    Button {
                        player.play(list, from: i)
                        close()
                    } label: { SongRow(track: t) }
                    .buttonStyle(.plain)
                    .rowLook()
                    .swipeActions(edge: .leading) { Button("次に再生") { player.playNext([t]) }.tint(.vermilion) }
                    .swipeActions(edge: .trailing, allowsFullSwipe: false) { Button("削除", role: .destructive) { deleting = t } }
                    .contextMenu {
                        Button("次に再生", systemImage: "text.insert") { player.playNext([t]) }
                        Button("最後に追加", systemImage: "text.append") { player.append([t]) }
                        Button(library.favourites.contains(t.id) ? "お気に入りから外す" : "お気に入りに入れる", systemImage: "heart") { library.toggleFavourite(t.id) }
                        Menu("リストに追加", systemImage: "text.badge.plus") {
                            ForEach(library.playlists) { p in Button(p.name) { library.change(p.id) { $0.tracks.append(t.id) } } }
                            Button("新しいリスト", systemImage: "plus") { library.newPlaylist(t.title, with: [t.id]) }
                        }
                        ShareLink("ファイルを共有", item: t.url)
                        Button("削除", systemImage: "trash", role: .destructive) { deleting = t }
                    }
                }
                .listLook()
                .refreshable {
                    library.scan()
                    await library.waitForScan()
                }
            }
        }
        .alert("「\(deleting?.title ?? "")」を削除しますか？", isPresented: Binding(get: { deleting != nil }, set: { if !$0 { deleting = nil } }), presenting: deleting) { t in
            Button("削除", role: .destructive) { library.delete(t) }
            Button("やめる", role: .cancel) {}
        } message: { _ in Text("この端末からファイルが消えます。") }
    }
}

private struct QueuePage: View {
    @EnvironmentObject private var library: Library
    @EnvironmentObject private var player: Player

    var body: some View {
        let q = player.queue
        VStack(spacing: 0) {
            HStack(spacing: 4) {
                Text(q.items.isEmpty ? "" : "\(q.index + 1) / \(q.items.count)").font(.noto(13)).monospacedDigit().foregroundStyle(.white.opacity(0.6))
                Spacer()
                Tap(symbol: "shuffle", label: "シャッフル", size: 16, on: q.shuffled) { player.toggleShuffle() }
                Tap(symbol: q.repeatMode == .one ? "repeat.1" : "repeat", label: ["くり返さない", "すべてくり返す", "1曲をくり返す"][q.repeatMode.rawValue], size: 16, on: q.repeatMode != .off) { player.nextRepeat() }
                    .accessibilityIdentifier("repeat")
            }
            .padding(.leading, 18).padding(.trailing, 6)
            if q.items.isEmpty {
                Nothing(text: "「曲」で選ぶと、ここに並びます。")
            } else {
                ScrollViewReader { s in
                    List {
                        ForEach(q.items) { e in
                            if let t = library.byID[e.track] {
                                Button { player.jump(e.id) } label: { SongRow(track: t, now: e.id == q.current?.id) }
                                    .buttonStyle(.plain).rowLook()
                                    .swipeActions(edge: .trailing) { if e.id != q.current?.id { Button("外す", role: .destructive) { player.remove([e.id]) } } }
                            }
                        }
                        .onMove { player.move(from: $0, to: $1) }
                    }
                    .listLook()
                    .onAppear { s.scrollTo(q.current?.id, anchor: .center) }
                }
                Text("長押しして動かすと、順番を変えられます").font(.noto(11)).foregroundStyle(.white.opacity(0.45)).padding(.vertical, 8)
            }
        }
    }
}

private struct ListsPage: View {
    @EnvironmentObject private var library: Library
    @EnvironmentObject private var player: Player
    let close: () -> Void
    @State private var open: UUID?
    @State private var naming = false
    @State private var renaming: Playlist?
    @State private var name = ""

    var body: some View {
        if let p = library.playlists.first(where: { $0.id == open }) { inside(p) } else { all }
    }

    private var all: some View {
        VStack(alignment: .leading, spacing: 0) {
            Button {
                name = ""
                naming = true
            } label: { Label("新しいリスト", systemImage: "plus").font(.noto(15, 600)).frame(height: 44).contentShape(Rectangle()) }
                .buttonStyle(.plain).padding(.horizontal, 18).padding(.top, 8)
            if library.playlists.isEmpty {
                Nothing(text: "好きな曲を集めておけます。\n「曲」で長押しすると、リストに入れられます。")
            } else {
                List(library.playlists) { p in
                    Button { open = p.id } label: {
                        HStack(spacing: 12) {
                            if let t = library.tracks(of: p).first { Thumb(track: t) } else { Color.white.opacity(0.07).frame(width: 46, height: 46).clipShape(RoundedRectangle(cornerRadius: 2)) }
                            VStack(alignment: .leading, spacing: 2) {
                                Text(p.name).font(.noto(15, 600)).lineLimit(1)
                                Text("\(library.tracks(of: p).count)曲").font(.noto(12)).foregroundStyle(.white.opacity(0.6))
                            }
                            Spacer()
                        }
                        .contentShape(Rectangle())
                    }
                    .buttonStyle(.plain).rowLook()
                    .swipeActions(edge: .trailing, allowsFullSwipe: false) { Button("削除", role: .destructive) { library.deletePlaylist(p.id) } }
                }
                .listLook()
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        .alert("新しいリスト", isPresented: $naming) {
            TextField("名前", text: $name)
            Button("作る") { library.newPlaylist(name) }
            Button("やめる", role: .cancel) {}
        }
    }

    private func inside(_ p: Playlist) -> some View {
        let songs = library.tracks(of: p)
        return VStack(alignment: .leading, spacing: 0) {
            HStack(spacing: 2) {
                Tap(symbol: "chevron.left", label: "戻る", size: 16) { open = nil }
                Text(p.name).font(.noto(17, 700)).lineLimit(1)
                Spacer()
                if !songs.isEmpty {
                    Tap(symbol: "shuffle", label: "シャッフル再生", size: 16) {
                        player.shuffle(songs)
                        close()
                    }
                    Tap(symbol: "play.fill", label: "再生", size: 17) {
                        player.play(songs, from: 0)
                        close()
                    }
                }
                Tap(symbol: "pencil", label: "名前を変える", size: 16) {
                    name = p.name
                    renaming = p
                }
            }
            .padding(.horizontal, 6).padding(.top, 4)
            if songs.isEmpty {
                Nothing(text: "まだ曲がありません。「曲」で長押しして追加してください。")
            } else {
                List {
                    ForEach(Array(songs.enumerated()), id: \.offset) { i, t in
                        Button {
                            player.play(songs, from: i)
                            close()
                        } label: { SongRow(track: t) }
                        .buttonStyle(.plain).rowLook()
                    }
                    .onDelete { at in library.change(p.id) { $0.tracks = songs.enumerated().filter { !at.contains($0.offset) }.map(\.element.id) } }
                    .onMove { from, to in
                        var s = songs.map(\.id)
                        s.move(fromOffsets: from, toOffset: to)
                        library.change(p.id) { $0.tracks = s }
                    }
                }
                .listLook()
            }
        }
        .alert("名前を変える", isPresented: Binding(get: { renaming != nil }, set: { if !$0 { renaming = nil } }), presenting: renaming) { r in
            TextField("名前", text: $name)
            Button("変える") { if !name.trimmingCharacters(in: .whitespaces).isEmpty { library.change(r.id) { $0.name = name } } }
            Button("やめる", role: .cancel) {}
        }
    }
}

private struct SoundPage: View {
    @EnvironmentObject private var player: Player
    private static let speeds = [0.5, 0.75, 0.9, 1, 1.1, 1.25, 1.5, 2]
    private static let presets: [(String, [Float])] = [
        ("低音", [6, 5, 4, 2, 0, 0, 0, 0, 0, 0]), ("歌", [-2, -1, 0, 1, 2, 3, 3, 2, 0, 0]),
        ("高音", [0, 0, 0, 0, 0, 0, 1, 3, 5, 6]), ("夜", [-6, -4, -2, 0, 1, 1, 0, -1, -2, -3]),
    ]

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 30) {
                part("速さ", value: String(format: "%g倍", player.speed)) {
                    Slider(value: Binding(get: { player.speed }, set: { player.speed = ($0 * 20).rounded() / 20 }), in: 0.5...2).accessibilityLabel("速さ")
                    chips(Self.speeds.map { String(format: "%g", $0) }, on: Self.speeds.firstIndex(of: player.speed)) { player.speed = Self.speeds[$0] }
                    Toggle("音の高さを変えない", isOn: $player.keepPitch).font(.noto(14))
                    if !player.keepPitch { hint("レコードを遅く回したように、音も低くなります。") }
                }
                if player.current != nil { loops }
                if player.details.hasStems {
                    part("歌と伴奏") {
                        level("歌", $player.vocal)
                        level("伴奏", $player.accompaniment)
                        if player.vocal != 1 || player.accompaniment != 1 {
                            Button("元に戻す") { (player.vocal, player.accompaniment) = (1, 1) }.font(.noto(14, 600)).foregroundStyle(Color.vermilion).buttonStyle(.plain)
                        }
                    }
                }
                sleep
                VStack(alignment: .leading, spacing: 14) {
                    Toggle(isOn: $player.eqOn) { Text("イコライザー").font(.noto(17, 700)) }
                    if player.eqOn {
                        chips(Self.presets.map(\.0) + ["平ら"], on: (Self.presets.map(\.1) + [[Float](repeating: 0, count: 10)]).firstIndex(of: player.eq)) { i in
                            player.eq = i < Self.presets.count ? Self.presets[i].1 : [Float](repeating: 0, count: 10)
                        }
                        ForEach(0..<10, id: \.self) { i in
                            HStack(spacing: 10) {
                                Text(Player.bands[i] >= 1000 ? "\(Int(Player.bands[i] / 1000))k" : "\(Int(Player.bands[i]))").font(.noto(12)).monospacedDigit().frame(width: 32, alignment: .trailing).foregroundStyle(.white.opacity(0.7))
                                Slider(value: Binding(get: { player.eq[i] }, set: { player.eq[i] = $0.rounded() }), in: -12...12).accessibilityLabel("\(Int(Player.bands[i]))ヘルツ")
                                Text(String(format: "%+.0f", player.eq[i])).font(.noto(12)).monospacedDigit().frame(width: 30, alignment: .trailing)
                            }
                        }
                    }
                }
            }
            .padding(20)
        }
        .accessibilityIdentifier("sound-page")
    }

    @ViewBuilder private var loops: some View {
        part("くり返す場所") {
            let l = player.details.loops
            if !l.isEmpty {
                hint("この曲には、つなぎ目のないループが入っています。")
                chips(["しない"] + l.enumerated().map { $1.name.isEmpty ? "ループ\($0 + 1)" : $1.name }, on: player.songLoop.map { $0 + 1 } ?? (player.markA == nil ? 0 : nil)) { player.setSongLoop($0 == 0 ? nil : $0 - 1) }
            }
            HStack(spacing: 10) {
                Button(player.markA.map { "A \(clock($0))" } ?? "ここをAに") { player.setMarkA() }.buttonStyle(Slab(filled: player.markA != nil)).accessibilityIdentifier("mark-a")
                Button(player.markB.map { "B \(clock($0))" } ?? "ここをBに") { player.setMarkB() }.buttonStyle(Slab(filled: player.markB != nil)).disabled(player.markA == nil).opacity(player.markA == nil ? 0.45 : 1).accessibilityIdentifier("mark-b")
                if player.markA != nil { Tap(symbol: "xmark", label: "ABを消す", size: 15) { player.clearLoops() } }
            }
            .monospacedDigit()
            hint("AからBまでを、くり返し再生します。")
        }
    }

    private var sleep: some View {
        part("おやすみタイマー", value: sleepText) {
            chips(["切", "15分", "30分", "60分", "この曲まで"], on: player.sleep == nil ? 0 : player.sleep == .endOfSong ? 4 : nil) { i in
                player.setSleep(i == 0 ? nil : i == 4 ? .endOfSong : .at(Date().addingTimeInterval([0, 15, 30, 60][i] * 60)))
            }
        }
    }

    private var sleepText: String? {
        guard case .at(let d) = player.sleep else { return nil }
        return d.formatted(date: .omitted, time: .shortened) + " に止まります"
    }

    private func part<C: View>(_ title: String, value: String? = nil, @ViewBuilder _ content: () -> C) -> some View {
        VStack(alignment: .leading, spacing: 14) {
            HStack(alignment: .firstTextBaseline) {
                Text(title).font(.noto(17, 700))
                Spacer()
                if let value { Text(value).font(.noto(14)).monospacedDigit().foregroundStyle(.white.opacity(0.7)) }
            }
            content()
        }
    }

    private func hint(_ t: String) -> some View { Text(t).font(.noto(12)).foregroundStyle(.white.opacity(0.55)) }

    private func level(_ name: String, _ v: Binding<Float>) -> some View {
        HStack(spacing: 12) {
            Text(name).font(.noto(14)).frame(width: 40, alignment: .leading)
            Slider(value: v, in: 0...1).accessibilityLabel(name)
            Text("\(Int((v.wrappedValue * 100).rounded()))%").font(.noto(12)).monospacedDigit().frame(width: 44, alignment: .trailing)
        }
    }

    private func chips(_ names: [String], on: Int?, _ act: @escaping (Int) -> Void) -> some View {
        ScrollView(.horizontal, showsIndicators: false) {
            HStack(spacing: 6) {
                ForEach(Array(names.enumerated()), id: \.offset) { i, n in
                    Button { act(i) } label: {
                        Text(n).font(.noto(13, on == i ? 700 : 500)).padding(.horizontal, 12).frame(minWidth: 40, minHeight: 36)
                            .background(on == i ? Color.vermilion : .white.opacity(0.09), in: RoundedRectangle(cornerRadius: 3))
                    }
                    .buttonStyle(.plain)
                    .accessibilityAddTraits(on == i ? .isSelected : [])
                }
            }
        }
        .scrollClipDisabled()
    }
}
