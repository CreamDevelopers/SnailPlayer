import SwiftUI
import UniformTypeIdentifiers

@main
struct SnailApp: App {
    @StateObject private var library: Library
    @StateObject private var player: Player

    init() {
        let l = Library()
        _library = StateObject(wrappedValue: l)
        _player = StateObject(wrappedValue: Player(library: l))
    }

    var body: some Scene {
        WindowGroup {
            RootView().environmentObject(library).environmentObject(player).preferredColorScheme(.dark)
        }
    }
}

struct RootView: View {
    @EnvironmentObject private var library: Library
    @EnvironmentObject private var player: Player
    @Environment(\.scenePhase) private var phase
    @Environment(\.horizontalSizeClass) private var across
    @State private var panelOpen = false
    @State private var importing = false

    private static let types: [UTType] = [.folder, .audio, .movie] + (Array(["kt3", "kt4", "lrc"]).compactMap { UTType(filenameExtension: $0) })

    var body: some View {
        let beside = across == .regular
        HStack(spacing: 0) {
            StageView(panelOpen: $panelOpen, importing: $importing)
            if beside, panelOpen {
                PanelView(importing: $importing) { withAnimation(.easeOut(duration: 0.25)) { panelOpen = false } }
                    .frame(width: 390)
                    .transition(.move(edge: .trailing))
            }
        }
        .background(Color.ink.ignoresSafeArea())
        .sheet(isPresented: Binding(get: { panelOpen && !beside }, set: { if !beside { panelOpen = $0 } })) {
            PanelView(importing: $importing) { panelOpen = false }
                .presentationDetents([.large])
                .presentationCornerRadius(10)
                .modifier(Importer(on: $importing, active: true))
                .modifier(Notices())
        }
        .modifier(Importer(on: $importing, active: beside || !panelOpen))
        .modifier(Notices(active: beside || !panelOpen))
        .onOpenURL { u in
            Task {
                let ids = await library.add([u])
                let t = ids.compactMap { library.byID[$0] }
                if !t.isEmpty { player.play(t, from: 0) }
            }
        }
        .onChange(of: phase, initial: true) { if phase == .active { library.scan() } }
        .task {
            await library.waitForScan()
            #if targetEnvironment(simulator)
            await importForTests()
            #endif
            player.restore()
        }
    }

    #if targetEnvironment(simulator)
    /// The tests hand over their songs from the computer's disk.
    private func importForTests() async {
        guard let p = ProcessInfo.processInfo.environment["SNAIL_IMPORT"] else { return }
        await library.add([URL(filePath: p)])
    }
    #endif

    /// The file picker; it must hang on whatever is in front.
    private struct Importer: ViewModifier {
        @EnvironmentObject private var library: Library
        @Binding var on: Bool
        let active: Bool

        func body(content: Content) -> some View {
            content.fileImporter(isPresented: Binding(get: { on && active }, set: { if active { on = $0 } }), allowedContentTypes: RootView.types, allowsMultipleSelection: true) { r in
                switch r {
                case .success(let urls): Task { await library.add(urls) }
                case .failure: library.message = "ファイルを開けませんでした"
                }
            }
        }
    }

    private struct Notices: ViewModifier {
        @EnvironmentObject private var library: Library
        @EnvironmentObject private var player: Player
        var active = true

        func body(content: Content) -> some View {
            let text = library.message ?? player.message
            content.alert(text ?? "", isPresented: Binding(get: { active && text != nil }, set: { if !$0, active { (library.message, player.message) = (nil, nil) } })) { Button("閉じる") {} }
        }
    }
}
