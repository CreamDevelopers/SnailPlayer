import CoreText
import SwiftUI
import UIKit

extension Color {
    static let ink = Color(red: 0x23 / 255, green: 0x26 / 255, blue: 0x2D / 255)
    static let deep = Color(red: 0x1A / 255, green: 0x1C / 255, blue: 0x22 / 255)
    static let vermilion = Color(red: 0xE9 / 255, green: 0x55 / 255, blue: 0x2F / 255)
    static let cream = Color(red: 0xF6 / 255, green: 0xE9 / 255, blue: 0xDC / 255)
}

/// Noto Sans JP, a gothic face, at any weight.
enum Face {
    private static let lock = NSLock()
    private static var made: [String: UIFont] = [:]

    static func ui(_ size: CGFloat, _ weight: Int = 400) -> UIFont {
        // Follows the text size the user chose, within what the layout bears.
        let s = min(size * 1.3, UIFontMetrics.default.scaledValue(for: size)).rounded()
        lock.lock()
        defer { lock.unlock() }
        if let f = made["\(s)-\(weight)"] { return f }
        let wght = 0x77676874  // 'wght'
        let d = UIFontDescriptor(fontAttributes: [.family: "Noto Sans JP", UIFontDescriptor.AttributeName(rawValue: kCTFontVariationAttribute as String): [wght: weight]])
        let f = UIFont(descriptor: d, size: s)
        made["\(s)-\(weight)"] = f
        return f
    }
}

extension Font {
    static func noto(_ size: CGFloat, _ weight: Int = 400) -> Font { Font(Face.ui(size, weight) as CTFont) }
}

func clock(_ t: Double) -> String {
    let s = Int(max(0, t.isFinite ? t : 0))
    return s >= 3600 ? String(format: "%d:%02d:%02d", s / 3600, s / 60 % 60, s % 60) : String(format: "%d:%02d", s / 60, s % 60)
}

/// A bare symbol to press, large enough for a thumb.
struct Tap: View {
    let symbol: String
    let label: String
    var size: CGFloat = 20
    var on = false
    let act: () -> Void

    var body: some View {
        Button(action: act) {
            Image(systemName: symbol)
                .font(.system(size: size, weight: .medium))
                .foregroundStyle(on ? Color.vermilion : .white)
                .frame(width: 48, height: 48)
                .contentShape(Rectangle())
        }
        .buttonStyle(Pressed())
        .accessibilityLabel(label)
    }
}

struct Pressed: ButtonStyle {
    func makeBody(configuration: Configuration) -> some View {
        configuration.label.opacity(configuration.isPressed ? 0.45 : 1).animation(.easeOut(duration: 0.15), value: configuration.isPressed)
    }
}

/// A plain filled button.
struct Slab: ButtonStyle {
    var filled = true
    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .font(.noto(15, 600))
            .foregroundStyle(filled ? .white : .white.opacity(0.9))
            .padding(.horizontal, 18)
            .frame(minHeight: 46)
            .background(filled ? Color.vermilion : Color.white.opacity(0.1), in: RoundedRectangle(cornerRadius: 3))
            .opacity(configuration.isPressed ? 0.6 : 1)
    }
}

/// A small cover in a list.
struct Thumb: View {
    let track: Track
    var side: CGFloat = 46
    @State private var image: UIImage?

    var body: some View {
        ZStack {
            Color.white.opacity(0.07)
            if let i = image ?? ArtStore.shared.cachedSmall(track) { Image(uiImage: i).resizable().scaledToFill() }
        }
        .frame(width: side, height: side)
        .clipShape(RoundedRectangle(cornerRadius: 2))
        .task(id: track) { image = await ArtStore.shared.image(track, small: true) }
        .accessibilityHidden(true)
    }
}
