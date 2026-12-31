import SnailCore
import SwiftUI

/// The player's snail: a soft body carrying a record. Drawn 100 units high, facing the way the music goes.
enum Snail {
    struct Pose {
        /// 1: withdrawn into its shell (paused).
        var hide = 1.0
        var stretch = 0.0, nod = 0.0, spin = 0.0
    }

    static func draw(_ g: GraphicsContext, foot: CGPoint, height: CGFloat, angle: CGFloat, label: Color, _ p: Pose) {
        var c = g
        c.translateBy(x: foot.x, y: foot.y)
        c.rotate(by: .radians(angle))
        c.scaleBy(x: height / 100, y: height / 100)
        let o = 1 - p.hide
        func mix(_ a: Double, _ b: Double, _ t: Double) -> Double { a + (b - a) * t }
        let tail = -58 * mix(1, 0.62, p.hide) + 5 * p.stretch * o
        let chest = mix(20, 44, o) + 5 * p.stretch * o
        let head = CGPoint(x: chest + 10 * o, y: mix(-12, -50, o) + p.nod * o)
        let round = StrokeStyle(lineWidth: 14, lineCap: .round, lineJoin: .round)
        var body = Path()
        body.move(to: CGPoint(x: tail, y: -3))
        body.addLine(to: CGPoint(x: chest - 14, y: -7))
        body.addCurve(to: head, control1: CGPoint(x: chest + 6, y: -8), control2: CGPoint(x: head.x - 8, y: head.y + 26))
        c.stroke(body, with: .color(.cream), style: round)
        if o > 0.05 {
            for (dx, dy) in [(3.0, -25.0), (17.0, -20.0)] {
                let eye = CGPoint(x: head.x + (dx + 3 * p.stretch) * o, y: head.y + dy * o)
                var stalk = Path()
                stalk.move(to: CGPoint(x: head.x + 1, y: head.y - 3))
                stalk.addLine(to: eye)
                c.stroke(stalk, with: .color(.cream), style: StrokeStyle(lineWidth: 4.5, lineCap: .round))
                c.fill(circle(eye, 4.6), with: .color(.cream))
            }
        }
        // The shell. The light on the grooves stands still; the label's mark turns.
        let at = CGPoint(x: -12, y: -44 + 3 * p.stretch * o + 4 * p.hide)
        c.fill(circle(at, 38), with: .color(Color(red: 0.106, green: 0.114, blue: 0.137)))
        for r in [33.0, 28, 23] { c.stroke(circle(at, r), with: .color(.white.opacity(0.18)), lineWidth: 1.3) }
        for i in 0..<2 {
            var wedge = Path()
            wedge.move(to: at)
            let from = -2.2 + Double(i) * .pi
            wedge.addArc(center: at, radius: 36, startAngle: .radians(from), endAngle: .radians(from + 0.5), clockwise: false)
            wedge.closeSubpath()
            c.fill(wedge, with: .color(.white.opacity(0.15)))
        }
        c.fill(circle(at, 15.5), with: .color(label))
        var mark = Path()
        mark.move(to: CGPoint(x: at.x + cos(p.spin) * 6.5, y: at.y + sin(p.spin) * 6.5))
        mark.addLine(to: CGPoint(x: at.x + cos(p.spin) * 12.5, y: at.y + sin(p.spin) * 12.5))
        c.stroke(mark, with: .color(.white.opacity(0.86)), style: StrokeStyle(lineWidth: 3.4, lineCap: .round))
        c.fill(circle(at, 2.8), with: .color(.cream))
        c.stroke(circle(at, 38), with: .color(.white.opacity(0.24)), lineWidth: 1.2)
    }

    static func circle(_ c: CGPoint, _ r: CGFloat) -> Path { Path(ellipseIn: CGRect(x: c.x - r, y: c.y - r, width: r * 2, height: r * 2)) }
}

/// Moves the snail from one drawing to the next.
final class SnailMotion {
    private var last = 0.0
    private(set) var pose = Snail.Pose()

    func step(_ now: Double, playing: Bool, time: Double, timing: Timing, speed: Double, low: Float) {
        let dt = last == 0 ? 0 : min(0.1, max(0, now - last))
        last = now
        pose.hide += ((playing ? 0 : 1) - pose.hide) * min(1, dt * 6)
        if playing { pose.spin = (pose.spin + dt * 3.49 * speed).truncatingRemainder(dividingBy: 2 * .pi) }
        let beat = timing.bpm > 0 ? (time - timing.offset) * timing.bpm / 60 : time * 1.6
        pose.stretch = playing ? sin(beat * .pi) : pose.stretch * (1 - min(1, dt * 6))
        let hit = timing.pulse(at: time) ?? Double(low)
        pose.nod += ((playing ? hit * 5 : 0) - pose.nod) * min(1, dt * 18)
    }
}

/// Raindrops on the glass in front of the blurred cover.
final class RainField {
    private struct Drop {
        var x = 0.0, y = 0.0, r = 0.0, speed = 0.0, wait = 0.0, trail = 0.0, life = 0.0
    }
    private var beads: [Drop] = [], runners: [Drop] = [], trails: [Drop] = []
    private var size = CGSize.zero
    private var last = 0.0

    private func bead() -> Drop { Drop(x: .random(in: 0...size.width), y: .random(in: 0...size.height), r: 1.2 + pow(.random(in: 0...1), 3) * 5.5) }
    private func runner(_ y: Double) -> Drop { Drop(x: .random(in: 0...size.width), y: y, r: .random(in: 5...10), wait: .random(in: 0...9)) }

    func step(_ now: Double, _ s: CGSize, energy: Double) {
        let dt = last == 0 ? 0 : min(0.05, max(0, now - last))
        last = now
        guard s.width > 10, s.height > 10 else { return }
        if abs(s.width - size.width) > 1 || abs(s.height - size.height) > 1 {
            size = s
            let n = Int(min(130, max(40, s.width * s.height / 6500)))
            beads = (0..<n).map { _ in bead() }
            runners = (0..<max(4, n / 14)).map { _ in runner(.random(in: 0...s.height)) }
            trails = []
        }
        for i in trails.indices { trails[i].life -= dt }
        trails.removeAll { $0.life <= 0 }
        for i in runners.indices {
            var d = runners[i]
            d.wait -= dt * (0.5 + 2.2 * energy)
            if d.wait <= 0 {
                d.speed += (60 + 26 * d.r - d.speed) * min(1, dt * 1.6)
                let step = d.speed * dt
                d.y += step
                d.x += sin(d.y * 0.045 + d.r) * step * 0.09
                d.trail += step
                if d.trail > 22 {
                    d.trail = .random(in: -34...8)
                    if trails.count < 100 { trails.append(Drop(x: d.x + .random(in: -2.5...2.5), y: d.y - d.r, r: .random(in: 0.9...2.6), life: .random(in: 2...7))) }
                }
                for b in beads.indices where abs(beads[b].x - d.x) < d.r && beads[b].y > d.y && beads[b].y - d.y < d.r * 1.2 { beads[b] = bead() }
                if Double.random(in: 0...1) < dt * 0.22 { (d.wait, d.speed) = (.random(in: 0.6...3), 0) }
                if d.y > size.height + 20 { d = runner(-14) }
            }
            runners[i] = d
        }
    }

    /// A drop shows what is behind it upside down: the sky's colour below, the ground's above.
    func draw(_ g: GraphicsContext, top: Color, bottom: Color) {
        let inside = Gradient(colors: [bottom, top])
        for d in trails { g.fill(Snail.circle(CGPoint(x: d.x, y: d.y), d.r), with: .color(.white.opacity(0.2 * min(1, d.life / 2)))) }
        for d in beads + runners {
            let ry = d.r * (1.12 + min(0.5, d.speed / 500))
            if d.r < 2 {
                g.fill(Snail.circle(CGPoint(x: d.x, y: d.y), d.r), with: .color(.white.opacity(0.2)))
                continue
            }
            func oval(_ dx: Double, _ dy: Double, _ rx: Double, _ ry: Double) -> Path { Path(ellipseIn: CGRect(x: d.x + dx - rx, y: d.y + dy - ry, width: rx * 2, height: ry * 2)) }
            g.fill(oval(0, 1.2, d.r + 0.8, ry + 0.8), with: .color(.black.opacity(0.28)))
            g.fill(oval(0, 0, d.r, ry), with: .linearGradient(inside, startPoint: CGPoint(x: d.x, y: d.y - ry), endPoint: CGPoint(x: d.x, y: d.y + ry)))
            g.fill(oval(-0.32 * d.r, -0.42 * ry, d.r * 0.24, d.r * 0.17), with: .color(.white.opacity(0.75)))
        }
    }
}

/// The window the music is watched through.
struct Backdrop: View {
    @EnvironmentObject private var player: Player
    @Environment(\.accessibilityReduceMotion) private var still
    @Environment(\.scenePhase) private var phase
    @State private var rain = RainField()

    var body: some View {
        ZStack {
            player.palette.ground
            if let b = player.backdrop {
                GeometryReader { g in
                    Image(uiImage: b).resizable().interpolation(.high).scaledToFill()
                        .frame(width: g.size.width, height: g.size.height).clipped()
                }
                .opacity(0.72)
                .transition(.opacity)
                .id(ObjectIdentifier(b))
            }
            LinearGradient(colors: [.black.opacity(0.12), .black.opacity(0.18), .black.opacity(0.62)], startPoint: .top, endPoint: .bottom)
            if player.current != nil, !still {
                TimelineView(.animation(minimumInterval: 1 / 60, paused: !player.playing || phase != .active)) { t in
                    Canvas { g, size in
                        rain.step(t.date.timeIntervalSinceReferenceDate, size, energy: Double(player.level.all))
                        rain.draw(g, top: player.palette.glow, bottom: player.palette.ground)
                    }
                }
            }
        }
        .ignoresSafeArea()
        .accessibilityHidden(true)
    }
}

/// The seek bar: the song's loudness as a line of hills, and the snail walking over it.
struct HillBar: View {
    @EnvironmentObject private var player: Player
    @Environment(\.scenePhase) private var phase
    @State private var motion = SnailMotion()
    @State private var held: Double?
    @State private var settled = true
    @State private var grow = 0.0
    var snail: CGFloat = 34
    static let margin: CGFloat = 26

    private func height(_ u: Double) -> Double {
        let h = player.hill
        guard h.count > 1 else { return 0 }
        let x = min(max(u, 0), 1) * Double(h.count - 1), i = min(h.count - 2, Int(x)), f = x - Double(i)
        let s = f * f * (3 - 2 * f)
        return Double(h[i]) * (1 - s) + Double(h[i + 1]) * s
    }

    var body: some View {
        VStack(spacing: 2) {
            TimelineView(.animation(paused: phase != .active || (!player.playing && held == nil && settled))) { t in
                Canvas { g, size in draw(g, size, t.date.timeIntervalSinceReferenceDate) }
            }
            .frame(height: snail + 46)
            .contentShape(Rectangle())
            .gesture(scrub)
            TimelineView(.animation(minimumInterval: 0.25, paused: !player.playing && held == nil)) { _ in
                HStack {
                    Text(clock(held ?? player.time))
                        .foregroundStyle(held == nil ? .white.opacity(0.75) : player.palette.accent)
                    Spacer()
                    Text(clock(player.duration)).foregroundStyle(.white.opacity(0.5))
                }
                .font(.noto(12, 500)).monospacedDigit()
                .padding(.horizontal, Self.margin)
            }
        }
        .onChange(of: player.playing) { settle() }
        .onChange(of: player.hill) { settle() }
        .onAppear { settle() }
        .sensoryFeedback(.selection, trigger: held == nil)
        .accessibilityElement()
        .accessibilityLabel("再生位置")
        .accessibilityIdentifier("hill")
        .accessibilityValue("\(clock(player.time))、全体 \(clock(player.duration))")
        .accessibilityAdjustableAction { player.seek(player.time + ($0 == .increment ? 10 : -10)) }
    }

    /// Keeps drawing until what moves has come to rest.
    private func settle() {
        settled = false
        Task {
            try? await Task.sleep(for: .seconds(1.6))
            settled = true
        }
    }

    @State private var width: CGFloat = 1
    private var scrub: some Gesture {
        DragGesture(minimumDistance: 0)
            .onChanged { d in
                guard player.duration > 0 else { return }
                held = min(1, max(0, (d.location.x - Self.margin) / max(1, width - 2 * Self.margin))) * player.duration
            }
            .onEnded { _ in
                if let held { player.seek(held) }
                held = nil
                settle()
            }
    }

    private func draw(_ g: GraphicsContext, _ size: CGSize, _ now: Double) {
        if width != size.width { DispatchQueue.main.async { width = size.width } }
        let time = held ?? player.time
        motion.step(now, playing: player.playing && held == nil, time: time, timing: player.details.timing, speed: player.speed, low: player.level.low)
        let m = Self.margin, w = max(1, size.width - 2 * m), ground = size.height - 6, amp = size.height - snail * 1.15 - 8
        func y(_ x: Double) -> Double { ground - height((x - m) / w) * amp }
        let u = player.duration > 0 ? min(1, max(0, time / player.duration)) : 0
        let x = m + u * w

        var line = Path()
        line.move(to: CGPoint(x: 0, y: y(0)))
        for px in stride(from: 3.0, through: size.width, by: 3) { line.addLine(to: CGPoint(x: px, y: y(px))) }
        var land = line
        land.addLine(to: CGPoint(x: size.width, y: size.height))
        land.addLine(to: CGPoint(x: 0, y: size.height))
        land.closeSubpath()
        g.fill(land, with: .linearGradient(Gradient(colors: [.black.opacity(0.26), .black.opacity(0)]), startPoint: CGPoint(x: 0, y: ground - amp), endPoint: CGPoint(x: 0, y: size.height)))
        g.stroke(line, with: .color(.white.opacity(0.4)), style: StrokeStyle(lineWidth: 1.4, lineJoin: .round))

        func part(_ from: Double, _ to: Double, _ c: Color, _ lineWidth: CGFloat) {
            guard to > from else { return }
            var a = g
            a.clip(to: Path(CGRect(x: from, y: 0, width: to - from, height: size.height)))
            a.stroke(line, with: .color(c), style: StrokeStyle(lineWidth: lineWidth, lineCap: .round, lineJoin: .round))
        }
        part(m, x, player.palette.accent, 3)
        if player.duration > 0 {
            // The loop that is on, and A and B.
            let l = player.songLoop.map { player.details.loops[$0] }
            let a = player.markA ?? l?.start, b = player.markB ?? l.map { $0.end > 0 ? $0.end : player.duration }
            for t in [a, b].compactMap({ $0 }) {
                let px = m + min(1, t / player.duration) * w
                var flag = Path()
                flag.move(to: CGPoint(x: px, y: y(px) + 5))
                flag.addLine(to: CGPoint(x: px, y: y(px) - 11))
                g.stroke(flag, with: .color(.white), style: StrokeStyle(lineWidth: 2, lineCap: .round))
            }
            if let a, let b { part(m + a / player.duration * w, m + min(1, b / player.duration) * w, .white.opacity(0.35), 6) }
        }
        let d = Double(snail) * 0.4
        let foot = CGPoint(x: x, y: max(min(y(x), (y(x - d) + y(x + d)) / 2), 0) - 1)
        Snail.draw(g, foot: foot, height: snail, angle: atan2(y(x + d) - y(x - d), 2 * d) * 0.8, label: player.palette.accent, motion.pose)
    }
}
