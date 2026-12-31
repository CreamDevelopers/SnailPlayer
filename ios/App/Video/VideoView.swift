import AVFoundation
import SwiftUI

/// Shows a song's video at the time the music is at.
struct VideoView: UIViewRepresentable {
    let track: VideoTrack
    let time: () -> Double
    var fill = false

    func makeUIView(context: Context) -> VideoLayerView {
        let v = VideoLayerView()
        v.track = track
        v.time = time
        return v
    }

    func updateUIView(_ v: VideoLayerView, context: Context) {
        v.track = track
        v.time = time
        v.fill = fill
    }

    static func dismantleUIView(_ v: VideoLayerView, coordinator: ()) { v.stop() }
}

final class VideoLayerView: UIView {
    let display = AVSampleBufferDisplayLayer()
    var time: () -> Double = { 0 }
    var track: VideoTrack? {
        didSet {
            guard track !== oldValue else { return }
            display.flushAndRemoveImage()
            force = true
            setNeedsLayout()
        }
    }
    /// Covers the whole view, cutting off what sticks out.
    var fill = false {
        didSet {
            guard fill != oldValue else { return }
            display.videoGravity = fill ? .resizeAspectFill : .resizeAspect
            force = true // a paused picture has to be drawn again
        }
    }
    private var link: CADisplayLink?
    private var force = true
    private var format: CMFormatDescription?

    override init(frame: CGRect) {
        super.init(frame: frame)
        isUserInteractionEnabled = false
        backgroundColor = .clear
        clipsToBounds = true
        layer.addSublayer(display)
    }
    required init?(coder: NSCoder) { fatalError() }

    override func layoutSubviews() {
        super.layoutSubviews()
        let turns = track?.turns ?? 0
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        display.setAffineTransform(.identity)
        display.bounds = CGRect(origin: .zero, size: turns % 2 == 0 ? bounds.size : CGSize(width: bounds.height, height: bounds.width))
        display.position = CGPoint(x: bounds.midX, y: bounds.midY)
        display.setAffineTransform(CGAffineTransform(rotationAngle: CGFloat(turns) * .pi / 2))
        CATransaction.commit()
    }

    override func didMoveToWindow() {
        super.didMoveToWindow()
        stop()
        guard window != nil else { return }
        force = true
        let l = CADisplayLink(target: Weak(self), selector: #selector(Weak.tick))
        l.preferredFrameRateRange = CAFrameRateRange(minimum: 30, maximum: 120, preferred: 60)
        l.add(to: .main, forMode: .common)
        link = l
    }

    func stop() {
        link?.invalidate()
        link = nil
    }

    private final class Weak: NSObject {
        weak var view: VideoLayerView?
        init(_ v: VideoLayerView) { view = v }
        @objc func tick() { view?.step() }
    }

    private func step() {
        guard let track, UIApplication.shared.applicationState != .background else { return }
        let failed = display.status == .failed || display.requiresFlushToResumeDecoding
        if failed { display.flush() }
        let (f, isNew) = track.frame(at: time())
        guard let f, isNew || force || failed else { return }
        force = false
        if format == nil || !CMVideoFormatDescriptionMatchesImageBuffer(format!, imageBuffer: f.picture) {
            CMVideoFormatDescriptionCreateForImageBuffer(allocator: nil, imageBuffer: f.picture, formatDescriptionOut: &format)
        }
        guard let format else { return }
        var timing = CMSampleTimingInfo(duration: .invalid, presentationTimeStamp: .zero, decodeTimeStamp: .invalid)
        var sample: CMSampleBuffer?
        CMSampleBufferCreateReadyWithImageBuffer(allocator: nil, imageBuffer: f.picture, formatDescription: format, sampleTiming: &timing, sampleBufferOut: &sample)
        guard let sample, let list = CMSampleBufferGetSampleAttachmentsArray(sample, createIfNecessary: true) else { return }
        let first = unsafeBitCast(CFArrayGetValueAtIndex(list, 0), to: CFMutableDictionary.self)
        CFDictionarySetValue(first, Unmanaged.passUnretained(kCMSampleAttachmentKey_DisplayImmediately).toOpaque(), Unmanaged.passUnretained(kCFBooleanTrue).toOpaque())
        display.enqueue(sample)
    }
}
