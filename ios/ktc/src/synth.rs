//! Small KTC files for tests: a few held notes, or random but valid frames.

use ktc::bands::Layout;
use ktc::coding::{Frame, Group};
use ktc::format::{self, Header};
use ktc::transform::{Kind, M, MAX_SHORTS, N, NS, SHORTS};

pub fn header(chans: usize, sr: u32, len: usize) -> Header {
    Header { chans, sr, len, offsets: [-20, -20], fill: [0; 3], mixed_hz: 0, v3: false }
}

/// Notes held for `hold` frames each (chords of the frequencies given), at a comfortable level.
pub fn notes(sr: u32, seconds: f64, hold: usize, chords: &[&[f64]]) -> Vec<u8> {
    let len = (seconds * sr as f64) as usize;
    let l = Layout::new(sr, N, 0.0);
    let make = |sf: i32| {
        let mut frames: Vec<Frame> = (0..len.div_ceil(M) + 1)
            .map(|i| {
                let mut g = Group::new(&l, 1);
                for f in chords[i / hold % chords.len()] {
                    let k = (f / (sr as f64 / 2.0) * M as f64).round() as usize;
                    if let Some(b) = l.bands.iter().position(|(a, e)| (*a..*e).contains(&k)) {
                        for ch in 0..2 {
                            g.zero[b][ch] = false;
                            g.sf[b][ch] = sf;
                            g.q[ch][k] = if i % 2 == 0 { 6 } else { -6 };
                        }
                    }
                }
                Frame { groups: vec![g], ..Frame::empty() }
            })
            .collect();
        format::write(&header(2, sr, len), &mut frames)
    };
    // The loudest step that does not clip.
    let mut best = make(0);
    for sf in (-40..=60).step_by(4) {
        let data = make(sf);
        let peak = ktc::decode(&data).unwrap().ch.iter().flatten().fold(0f32, |a, v| a.max(v.abs()));
        if peak > 0.5 {
            break;
        }
        if peak > 0.0 {
            best = data;
        }
    }
    best
}

pub struct Rng(pub u64);

impl Rng {
    fn next(&mut self) -> u32 {
        self.0 ^= self.0 << 13;
        self.0 ^= self.0 >> 7;
        self.0 ^= self.0 << 17;
        (self.0 >> 16) as u32
    }
    fn range(&mut self, lo: i32, hi: i32) -> i32 {
        lo + (self.next() % (hi - lo + 1) as u32) as i32
    }
}

/// Noise that uses long and short windows, so blocks overlap in every way.
pub fn random(chans: usize, sr: u32, len: usize, seed: u64) -> Vec<u8> {
    let mut r = Rng(seed);
    let (ll, ls) = (Layout::new(sr, N, 0.0), Layout::new(sr, NS, 0.0));
    let mut kind = Kind::Long;
    let mut group = |l: &Layout, rows: usize, r: &mut Rng| {
        let mut g = Group::new(l, rows);
        for (b, (a, e)) in l.bands.iter().enumerate() {
            for ch in 0..chans {
                if r.range(0, 2) == 0 {
                    continue;
                }
                g.zero[b][ch] = false;
                g.sf[b][ch] = r.range(0, 12);
                for j in 0..rows {
                    for k in *a..*e {
                        g.q[ch][j * l.m + k] = r.range(-3, 3);
                    }
                }
            }
        }
        g
    };
    let mut frames = Vec::new();
    for _ in 0..len.div_ceil(M) + 1 {
        kind = match kind {
            Kind::Start => Kind::Short,
            Kind::Short => Kind::Stop,
            _ if r.range(0, 6) == 0 => Kind::Start,
            _ => Kind::Long,
        };
        let groups = if kind == Kind::Short { vec![group(&ls, SHORTS, &mut r)] } else { vec![group(&ll, 1, &mut r)] };
        frames.push(Frame { kind, groups, env: [0; MAX_SHORTS], ..Frame::empty() });
    }
    format::write(&header(chans, sr, len), &mut frames)
}
