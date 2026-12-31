use snailktc::{synth, with_decoder};

fn reference(data: &[u8]) -> Vec<f32> {
    let a = ktc::decode(data).unwrap();
    (0..a.len()).flat_map(|i| a.ch.iter().map(move |c| c[i]).collect::<Vec<_>>()).collect()
}

fn check(data: &[u8], seeks: &[u64]) {
    let want = reference(data);
    with_decoder(data, |d| {
        let ch = d.info().chans;
        let same = |at: usize, got: &[f32], what: &str| {
            for (i, (g, w)) in got.iter().zip(&want[at * ch..]).enumerate() {
                assert!((g - w).abs() < 1e-5, "{what}: sample {} is {g}, not {w}", at + i / ch);
            }
        };
        // From the start to the end in odd portions.
        let mut buf = vec![0f32; 777 * ch];
        let mut at = 0;
        loop {
            let n = d.read(&mut buf).unwrap();
            if n == 0 {
                break;
            }
            same(at, &buf[..n * ch], "straight");
            at += n;
        }
        assert_eq!(at * ch, want.len());
        for s in seeks {
            d.seek(*s).unwrap();
            let mut buf = vec![0f32; 5000 * ch];
            let n = d.read(&mut buf).unwrap();
            assert_eq!(n, 5000.min(want.len() / ch - (*s as usize).min(want.len() / ch)));
            same(*s as usize, &buf[..n * ch], &format!("after a seek to {s}"));
        }
    })
    .unwrap();
}

#[test]
fn matches_the_reference() {
    check(&synth::random(2, 48000, 200_000, 1), &[0, 1, 1023, 1024, 100_000, 99_000, 199_999, 200_000, 5]);
    check(&synth::random(1, 44100, 90_001, 2), &[40_000, 90_000, 0]);
}

#[test]
fn matches_across_chunks() {
    let c = 1024 * 1024u64;
    let data = synth::random(2, 48000, c as usize * 2 + 70_000, 3);
    check(&data, &[c - 1025, c - 1024, c - 1, c, c + 1, 2 * c + 5000, 10, c + 900_000, 2 * c - 500]);
}

#[test]
fn damaged_data_is_an_error() {
    let mut data = synth::random(2, 48000, 50_000, 4);
    assert!(with_decoder(&data[..10], |_| ()).is_err());
    assert!(with_decoder(b"KTC\0", |_| ()).is_err());
    let n = data.len();
    for i in (40..n).step_by(7) {
        data[i] ^= 0x5a;
    }
    // Whatever comes out, the C interface must not bring the app down.
    unsafe {
        let d = snailktc::snail_ktc_open(data.as_ptr(), n);
        if !d.is_null() {
            let mut buf = vec![0f32; 4096 * 2];
            for _ in 0..40 {
                if snailktc::snail_ktc_read(d, buf.as_mut_ptr(), 4096) <= 0 {
                    break;
                }
            }
            snailktc::snail_ktc_close(d);
        }
    }
}
