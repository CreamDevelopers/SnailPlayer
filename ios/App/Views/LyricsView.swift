import SnailCore
import SwiftUI

/// The song's words. The line being sung is lit; a tap goes to a line.
struct LyricsView: View {
    @EnvironmentObject private var player: Player
    var size: CGFloat = 24
    /// Set while the user looks around by hand.
    @State private var free: Date?

    private var lyrics: Lyrics { player.details.lyrics }

    var body: some View {
        GeometryReader { box in
            ScrollViewReader { scroll in
                ScrollView(showsIndicators: false) {
                    VStack(alignment: .leading, spacing: size * 0.75) {
                        ForEach(Array(lyrics.lines.enumerated()), id: \.offset) { i, line in row(i, line) }
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(.vertical, lyrics.isSynced ? box.size.height * 0.4 : 24)
                }
                .mask(LinearGradient(stops: [.init(color: .clear, location: 0), .init(color: .black, location: 0.16), .init(color: .black, location: 0.78), .init(color: .clear, location: 1)], startPoint: .top, endPoint: .bottom))
                .simultaneousGesture(DragGesture(minimumDistance: 6).onChanged { _ in free = Date() })
                .onChange(of: player.lyricIndex) { follow(scroll) }
                .onChange(of: box.size) { follow(scroll) }
                .onAppear { follow(scroll, animated: false) }
                .id(player.current?.id)
            }
        }
    }

    private func follow(_ scroll: ScrollViewProxy, animated: Bool = true) {
        if let free, Date().timeIntervalSince(free) < 4 { return }
        guard lyrics.isSynced else { return }
        withAnimation(animated ? .spring(response: 0.55, dampingFraction: 0.86) : nil) { scroll.scrollTo(player.lyricIndex ?? 0, anchor: UnitPoint(x: 0, y: 0.42)) }
    }

    @ViewBuilder private func row(_ i: Int, _ line: Lyrics.Line) -> some View {
        let now = i == player.lyricIndex
        let far = lyrics.isSynced ? abs(i - (player.lyricIndex ?? -1)) : 0
        VStack(alignment: .leading, spacing: 4) {
            Text(line.text.isEmpty ? (lyrics.isSynced ? "♪" : " ") : line.text)
                .font(.noto(size, lyrics.isSynced ? 700 : 500))
                .foregroundStyle(.white.opacity(!lyrics.isSynced ? 0.9 : now ? 1 : max(0.24, 0.5 - Double(far) * 0.07)))
            if now, let s = player.secondLine {
                Text(s).font(.noto(size * 0.62, 500)).foregroundStyle(.white.opacity(0.75)).transition(.opacity)
            }
        }
        .fixedSize(horizontal: false, vertical: true)
        .shadow(color: .black.opacity(now ? 0.35 : 0), radius: 6, y: 1)
        .animation(.easeOut(duration: 0.3), value: now)
        .id(i)
        .contentShape(Rectangle())
        .onTapGesture {
            guard lyrics.isSynced else { return }
            free = nil
            player.seek(line.time)
        }
        .accessibilityAddTraits(lyrics.isSynced ? .isButton : [])
    }
}

/// The line now, over a video.
struct LyricCaption: View {
    @EnvironmentObject private var player: Player
    var size: CGFloat = 26

    var body: some View {
        let l = player.details.lyrics
        VStack(alignment: .leading, spacing: 4) {
            if let i = player.lyricIndex, !l.lines[i].text.isEmpty {
                Text(l.lines[i].text).font(.noto(size, 700)).foregroundStyle(.white)
                if let s = player.secondLine { Text(s).font(.noto(size * 0.62, 500)).foregroundStyle(.white.opacity(0.85)) }
            }
        }
        .shadow(color: .black.opacity(0.85), radius: 3, y: 1)
        .shadow(color: .black.opacity(0.5), radius: 10)
        .frame(maxWidth: .infinity, alignment: .leading)
        .id(player.lyricIndex)
        .transition(.opacity)
        .animation(.easeOut(duration: 0.22), value: player.lyricIndex)
        .allowsHitTesting(false)
    }
}

/// A picture of one line, to keep or send.
struct LyricCard: View {
    let image: UIImage
    let line: String
    let title: String
    let artist: String
    let palette: Palette

    var body: some View {
        ZStack(alignment: .bottomLeading) {
            Image(uiImage: image).resizable().scaledToFill().frame(width: 1080, height: 1350).clipped()
            LinearGradient(colors: [.black.opacity(0.05), .black.opacity(0.78)], startPoint: .top, endPoint: .bottom)
            VStack(alignment: .leading, spacing: 36) {
                Text(line).font(Font(UIFont(descriptor: Face.ui(20, 700).fontDescriptor, size: 78) as CTFont)).lineSpacing(14).minimumScaleFactor(0.4)
                Rectangle().fill(palette.accent).frame(width: 90, height: 7)
                Text(artist.isEmpty ? title : "\(title) ・ \(artist)").font(Font(UIFont(descriptor: Face.ui(20, 500).fontDescriptor, size: 36) as CTFont)).opacity(0.85).lineLimit(2)
            }
            .foregroundStyle(.white)
            .padding(80)
        }
        .frame(width: 1080, height: 1350)
    }

    @MainActor static func render(_ player: Player) -> UIImage? {
        guard let t = player.current, let art = player.art else { return nil }
        let l = player.details.lyrics
        let text = player.lyricIndex.map { l.lines[$0].text } ?? ""
        let r = ImageRenderer(content: LyricCard(image: art, line: text.isEmpty ? t.title : text, title: t.title, artist: t.artist, palette: player.palette))
        r.scale = 1
        r.isOpaque = true
        return r.uiImage
    }
}

struct ShareSheet: UIViewControllerRepresentable {
    let items: [Any]
    func makeUIViewController(context: Context) -> UIActivityViewController { UIActivityViewController(activityItems: items, applicationActivities: nil) }
    func updateUIViewController(_ c: UIActivityViewController, context: Context) {}
}
