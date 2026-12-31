//! Writes a KTC file for the app's tests: cargo run --example tone -- <out.ktc> <seconds> <0: chords, 1: a tune>
fn main() {
    let a: Vec<String> = std::env::args().collect();
    let seconds: f64 = a[2].parse().unwrap();
    let chords: [&[f64]; 4] = [&[261.6, 329.6, 392.0], &[220.0, 261.6, 329.6], &[174.6, 220.0, 261.6], &[196.0, 246.9, 293.7]];
    let tune: [&[f64]; 8] = [&[523.3], &[587.3], &[659.3], &[784.0], &[659.3], &[587.3], &[523.3], &[440.0]];
    let (what, hold): (&[&[f64]], usize) = if a[3] == "1" { (&tune, 23) } else { (&chords, 47) };
    std::fs::write(&a[1], snailktc::synth::notes(48000, seconds, hold, what)).unwrap();
}
