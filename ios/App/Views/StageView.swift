import SwiftUI

/// The song that plays.
struct StageView: View {
    @EnvironmentObject private var player: Player
    @EnvironmentObject private var library: Library
    @Binding var panelOpen: Bool
    @Binding var importing: Bool
    @State private var resting = false
    @State private var touched = Date()
    @State private var card: Card?
    @AppStorage("showLyrics") private var showLyrics = true
    @AppStorage("fillVideo") private var fillVideo = true
    /// The video covers the screen although it is upright.
    @State private var expanded = false

    private struct Card: Identifiable {
        let id = UUID()
        let image: UIImage
    }

    var body: some View {
        GeometryReader { g in
            let wide = g.size.width > g.size.height * 1.05 && g.size.width > 560
            ZStack {
                if player.current == nil {
                    Welcome(importing: $importing, panelOpen: $panelOpen)
                } else if wide || expanded, let v = player.video, !v.isBroken {
                    film(v, g.size, wide: wide)
                } else if wide {
                    side(g.size)
                } else {
                    tall(g.size)
                }
            }
        }
        .background { Backdrop() }
        .sheet(item: $card) { ShareSheet(items: [$0.image]).presentationDetents([.medium, .large]) }
        .statusBarHidden(resting)
        .persistentSystemOverlays(resting ? .hidden : .automatic)
        .onChange(of: player.playing) { touch() }
        .onChange(of: keepAwake, initial: true) { UIApplication.shared.isIdleTimerDisabled = keepAwake }
        .task(id: touched) {
            // The controls leave a playing video alone after a while.
            try? await Task.sleep(for: .seconds(4))
            guard !Task.isCancelled, player.playing, player.video != nil, !panelOpen, !UIAccessibility.isVoiceOverRunning else { return }
            withAnimation(.easeInOut(duration: 0.5)) { resting = true }
        }
    }

    private var keepAwake: Bool { player.playing && player.video != nil }

    private func touch() {
        touched = Date()
        if resting { withAnimation(.easeOut(duration: 0.25)) { resting = false } }
    }

    // ---------------------------------------------------------------- a video over the whole screen

    private var onPhone: Bool { UIDevice.current.userInterfaceIdiom == .phone }

    /// A phone turns to landscape for a wide video, even with its rotation locked.
    private func expand(_ v: VideoTrack) {
        touch()
        if onPhone, v.size.width > v.size.height {
            turn(.landscape) { expanded = true }
        } else {
            withAnimation(.easeInOut(duration: 0.3)) { expanded = true }
        }
    }

    private func shrink(wide: Bool) {
        touch()
        withAnimation(.easeInOut(duration: 0.3)) { expanded = false }
        if onPhone, wide { turn(.portrait) {} }
    }

    private func turn(_ to: UIInterfaceOrientationMask, otherwise: @escaping () -> Void) {
        let scenes = UIApplication.shared.connectedScenes.compactMap { $0 as? UIWindowScene }
        guard let scene = scenes.first(where: { $0.activationState == .foregroundActive }) else { return otherwise() }
        scene.requestGeometryUpdate(.iOS(interfaceOrientations: to)) { _ in DispatchQueue.main.async { otherwise() } }
    }

    private func film(_ v: VideoTrack, _ size: CGSize, wide: Bool) -> some View {
        ZStack(alignment: .bottom) {
            VideoView(track: v, time: { player.time }, fill: fillVideo).ignoresSafeArea()
                .background(Color.black.opacity(0.55).ignoresSafeArea())
            // Reaches the very edges, below the home bar too.
            LinearGradient(stops: [
                .init(color: .black.opacity(resting ? 0 : 0.45), location: 0),
                .init(color: .clear, location: 0.22),
                .init(color: .clear, location: 0.45),
                .init(color: .black.opacity(resting ? 0.35 : 0.72), location: 1),
            ], startPoint: .top, endPoint: .bottom)
            .ignoresSafeArea().allowsHitTesting(false)
            Color.clear.contentShape(Rectangle()).ignoresSafeArea()
                .onTapGesture { resting ? touch() : withAnimation(.easeInOut(duration: 0.25)) { resting = true } }
                .gesture(MagnifyGesture().onEnded { if abs($0.magnification - 1) > 0.08 { fillVideo = $0.magnification > 1 } })
            VStack(alignment: .leading, spacing: 0) {
                HStack(alignment: .top) {
                    heading(size: 20)
                    Spacer()
                    Tap(symbol: fillVideo ? "rectangle.arrowtriangle.2.inward" : "rectangle.arrowtriangle.2.outward", label: fillVideo ? "映像の全体を見せる" : "映像を画面いっぱいにする", size: 18, on: false) { act { fillVideo.toggle() } }
                    if !wide || onPhone {
                        Tap(symbol: "arrow.down.right.and.arrow.up.left", label: "全画面をやめる", size: 17, on: false) { shrink(wide: wide) }
                    }
                    corner
                }
                .opacity(resting ? 0 : 1)
                .allowsHitTesting(!resting)
                Spacer()
                if showLyrics { LyricCaption(size: size.width > 1000 ? 34 : 25).padding(.bottom, 10).padding(.horizontal, 6) }
                VStack(spacing: 0) {
                    HillBar(snail: 32).padding(.horizontal, -Self.edge)
                    controls
                }
                .opacity(resting ? 0 : 1)
                .frame(height: resting ? 24 : nil, alignment: .top)
                .allowsHitTesting(!resting)
            }
            .padding(.horizontal, Self.edge)
            .padding(.top, 14)
        }
    }

    private static let edge: CGFloat = 24

    // ---------------------------------------------------------------- cover left, words right

    private func side(_ size: CGSize) -> some View {
        let low = size.height < 500
        let art = min(size.width * 0.32, size.height * (low ? 0.42 : 0.5), 420)
        return VStack(spacing: 0) {
            HStack {
                Spacer()
                corner
            }
            .padding(.top, 8)
            .frame(height: 56)
            HStack(alignment: .center, spacing: size.width * 0.06) {
                VStack(alignment: .leading, spacing: low ? 10 : 18) {
                    cover.frame(maxWidth: art, maxHeight: art, alignment: .bottomLeading)
                    heading(size: low ? 18 : 26)
                }
                .frame(width: art, alignment: .leading)
                if hasWords { LyricsView(size: low ? 21 : min(34, size.width * 0.032)) } else { Spacer(minLength: 0) }
            }
            .padding(.horizontal, max(Self.edge, size.width * 0.05))
            .frame(maxHeight: .infinity)
            HillBar(snail: low ? 28 : 40)
            controls.padding(.horizontal, Self.edge)
        }
    }

    // ---------------------------------------------------------------- upright

    private func tall(_ size: CGSize) -> some View {
        let big = size.width > 600
        let words = hasWords
        let film = player.video.flatMap { $0.isBroken ? nil : $0 }
        return VStack(alignment: .leading, spacing: 0) {
            HStack {
                Spacer()
                corner
            }
            .padding(.horizontal, Self.edge)
            .frame(height: 52)
            if let film {
                VideoView(track: film, time: { player.time })
                    .aspectRatio(film.size, contentMode: .fit)
                    .frame(maxWidth: .infinity, maxHeight: size.height * (words ? 0.42 : 0.6))
                    .contentShape(Rectangle())
                    .onTapGesture { expand(film) }
                    .overlay(alignment: .bottomTrailing) {
                        Tap(symbol: "arrow.up.left.and.arrow.down.right", label: "映像を全画面にする", size: 17, on: false) { expand(film) }
                            .shadow(color: .black.opacity(0.6), radius: 4)
                    }
                    .padding(.top, words ? 0 : size.height * 0.1)
            } else {
                cover
                    .frame(maxWidth: words ? min(size.width * 0.5, 320) : min(size.width - 2 * Self.edge, 480), maxHeight: size.height * (words ? 0.27 : 0.46), alignment: .bottomLeading)
                    .padding(.horizontal, Self.edge)
                    .padding(.top, words ? 0 : size.height * 0.05)
            }
            heading(size: big ? 28 : 22).padding(.horizontal, Self.edge).padding(.top, 18)
            if words { LyricsView(size: big ? 32 : 24).padding(.horizontal, Self.edge).padding(.top, 6) } else { Spacer(minLength: 0) }
            HillBar(snail: big ? 42 : 36)
            controls.padding(.horizontal, 14)
        }
    }

    // ---------------------------------------------------------------- parts

    private var hasWords: Bool { showLyrics && !player.details.lyrics.isEmpty }

    @ViewBuilder private var cover: some View {
        if let a = player.art {
            Image(uiImage: a).resizable().scaledToFit()
                .clipShape(RoundedRectangle(cornerRadius: 3))
                .shadow(color: .black.opacity(0.4), radius: 18, y: 8)
                .accessibilityHidden(true)
        } else {
            Color.white.opacity(0.05).aspectRatio(1, contentMode: .fit)
        }
    }

    private func heading(size: CGFloat) -> some View {
        VStack(alignment: .leading, spacing: 3) {
            Text(player.current?.title ?? "").font(.noto(size, 700)).foregroundStyle(.white).lineLimit(2).accessibilityIdentifier("title")
            if let b = player.current?.byline, !b.isEmpty { Text(b).font(.noto(max(13, size * 0.55), 500)).foregroundStyle(.white.opacity(0.7)).lineLimit(1) }
        }
        .shadow(color: .black.opacity(0.4), radius: 5)
    }

    /// Top right: the heart and everything rarely needed.
    private var corner: some View {
        HStack(spacing: 0) {
            if let t = player.current {
                let on = library.favourites.contains(t.id)
                Tap(symbol: on ? "heart.fill" : "heart", label: on ? "お気に入りから外す" : "お気に入りに入れる", size: 18, on: on) { library.toggleFavourite(t.id) }
                Menu {
                    if !player.details.lyrics.isEmpty {
                        Button(showLyrics ? "歌詞を隠す" : "歌詞を表示", systemImage: "text.quote") { showLyrics.toggle() }
                    }
                    if player.video != nil { Button(fillVideo ? "映像の全体を見せる" : "映像を画面いっぱいにする", systemImage: "rectangle.arrowtriangle.2.outward") { fillVideo.toggle() } }
                    Button("歌詞カードを作る", systemImage: "photo") { card = LyricCard.render(player).map { Card(image: $0) } }
                    if !library.playlists.isEmpty {
                        Menu("リストに追加", systemImage: "text.badge.plus") {
                            ForEach(library.playlists) { p in Button(p.name) { library.change(p.id) { $0.tracks.append(t.id) } } }
                        }
                    }
                    ShareLink("ファイルを共有", item: t.url)
                } label: {
                    Image(systemName: "ellipsis").font(.system(size: 18, weight: .medium)).foregroundStyle(.white).frame(width: 48, height: 48).contentShape(Rectangle())
                }
                .accessibilityLabel("そのほか")
                .accessibilityIdentifier("more")
            }
        }
    }

    private var controls: some View {
        HStack(spacing: 0) {
            Tap(symbol: "shuffle", label: player.queue.shuffled ? "シャッフルを切る" : "シャッフル", size: 17, on: player.queue.shuffled) { act { player.toggleShuffle() } }
            Spacer()
            Tap(symbol: "backward.end.fill", label: "前の曲", size: 22) { act { player.previous() } }
            Spacer()
            Button { act { player.toggle() } } label: {
                Image(systemName: player.playing ? "pause.fill" : "play.fill")
                    .font(.system(size: 34)).foregroundStyle(.white).frame(width: 68, height: 60).contentShape(Rectangle())
                    .contentTransition(.symbolEffect(.replace))
            }
            .buttonStyle(Pressed())
            .keyboardShortcut(.space, modifiers: [])
            .accessibilityLabel(player.playing ? "一時停止" : "再生")
            .accessibilityIdentifier("play")
            Spacer()
            Tap(symbol: "forward.end.fill", label: "次の曲", size: 22) { act { player.next() } }
            Spacer()
            Tap(symbol: "music.note.list", label: "曲を選ぶ", size: 19, on: false) { withAnimation(.easeOut(duration: 0.28)) { panelOpen.toggle() } }
                .accessibilityIdentifier("open-panel")
        }
        .frame(maxWidth: 460)
        .frame(maxWidth: .infinity)
        .padding(.bottom, 6)
        .background {
            // For a keyboard.
            Group {
                Button("") { player.seek(player.time + 5) }.keyboardShortcut(.rightArrow, modifiers: [])
                Button("") { player.seek(player.time - 5) }.keyboardShortcut(.leftArrow, modifiers: [])
                Button("") { player.next() }.keyboardShortcut(.rightArrow, modifiers: .command)
                Button("") { player.previous() }.keyboardShortcut(.leftArrow, modifiers: .command)
            }
            .opacity(0).accessibilityHidden(true)
        }
    }

    private func act(_ work: () -> Void) {
        touch()
        work()
    }
}

/// Before there is a song.
struct Welcome: View {
    @EnvironmentObject private var library: Library
    @EnvironmentObject private var player: Player
    @Binding var importing: Bool
    @Binding var panelOpen: Bool

    var body: some View {
        GeometryReader { g in
            ZStack(alignment: .bottomLeading) {
                Color.ink.ignoresSafeArea()
                Canvas { c, size in
                    let ground = size.height * 0.5
                    var line = Path()
                    line.move(to: CGPoint(x: 0, y: ground + 4))
                    line.addCurve(to: CGPoint(x: size.width, y: ground - 16), control1: CGPoint(x: size.width * 0.35, y: ground + 26), control2: CGPoint(x: size.width * 0.6, y: ground - 34))
                    c.stroke(line, with: .color(.white.opacity(0.35)), lineWidth: 1.6)
                    let h = min(size.width * 0.42, size.height * 0.27)
                    Snail.draw(c, foot: CGPoint(x: size.width * 0.62, y: ground - 7), height: h, angle: -0.09, label: .vermilion, .init(hide: 0, stretch: 0.2, nod: 0, spin: -0.7))
                }
                .ignoresSafeArea()
                .accessibilityHidden(true)
                VStack(alignment: .leading, spacing: 14) {
                    if library.tracks.isEmpty {
                        Text("まだ曲がありません").font(.noto(26, 700))
                        Text("KT3、KT4、MP3、M4A、FLAC、WAV などを\n「ファイル」から追加できます。").font(.noto(15)).foregroundStyle(.white.opacity(0.7)).lineSpacing(4)
                        Button("曲を追加") { importing = true }.buttonStyle(Slab()).padding(.top, 8).accessibilityIdentifier("import")
                    } else {
                        Text("\(library.tracks.count)曲あります").font(.noto(26, 700))
                        HStack(spacing: 10) {
                            Button("曲を選ぶ") { panelOpen = true }.buttonStyle(Slab()).accessibilityIdentifier("open-panel")
                            Button("おまかせで再生") { player.shuffle(library.tracks) }.buttonStyle(Slab(filled: false))
                        }
                        .padding(.top, 8)
                    }
                }
                .foregroundStyle(.white)
                .padding(.horizontal, 28)
                .padding(.bottom, g.size.height * 0.13)
            }
        }
    }
}
