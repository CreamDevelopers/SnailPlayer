//! Writes a KTC file for the app's tests: cargo run --example tone -- <out.ktc> <seconds>
fn main() {
    let a: Vec<String> = std::env::args().collect();
    let seconds: f64 = a[2].parse().unwrap();
    let chords: [&[f64]; 4] = [&[261.6, 329.6, 392.0], &[220.0, 261.6, 329.6], &[174.6, 220.0, 261.6], &[196.0, 246.9, 293.7]];
    std::fs::write(&a[1], snailktc::synth::notes(48000, seconds, 47, &chords)).unwrap();
}
