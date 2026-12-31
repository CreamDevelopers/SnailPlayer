//! KTC for Swift: a pull decoder with exact seeking over the reference implementation's `Stream`.

#[doc(hidden)]
pub mod synth;

use std::panic::{catch_unwind, AssertUnwindSafe};

use ktc::format::CHUNK;
use ktc::{Info, Stream};

pub struct Decoder {
    // Borrows `info` and `data`; declared first so that it is dropped first.
    stream: Option<Stream<'static>>,
    info: Box<Info>,
    data: &'static [u8],
    block: Vec<Vec<f32>>,
    /// Frames per block: the stream gives a chunk of `CHUNK` blocks at a time.
    m: usize,
    /// First frame of `block`, and how much of it is there.
    start: i64,
    have: usize,
    pos: u64,
}

impl Decoder {
    /// # Safety
    /// `data` must outlive the decoder.
    unsafe fn new(data: &'static [u8]) -> Result<Self, String> {
        let info = Box::new(ktc::info(data)?);
        if info.chans == 0 || info.chans > 2 || info.sr == 0 || info.chunks() == 0 {
            return Err("unsupported KTC layout".into());
        }
        let m = ktc::transform::M;
        let block = vec![vec![0.0; m]; info.chans];
        let mut d = Decoder { stream: None, info, data, block, m, start: 0, have: 0, pos: 0 };
        d.open(0);
        Ok(d)
    }

    fn open(&mut self, chunk: usize) {
        self.stream = None;
        // The box does not move and is dropped after the stream.
        let info: &'static Info = unsafe { &*(&*self.info as *const Info) };
        self.stream = Some(Stream::from_chunk(self.data, info, chunk));
        self.have = 0;
    }

    /// Decodes the next block; false at the end.
    fn advance(&mut self) -> Result<bool, String> {
        let Some(s) = self.stream.as_mut() else { return Ok(false) };
        match s.next(&mut self.block)? {
            Some(start) => {
                self.start = start as i64;
                self.have = self.m;
                Ok(true)
            }
            None => {
                self.have = 0;
                self.stream = None;
                Ok(false)
            }
        }
    }

    pub fn seek(&mut self, frame: u64) -> Result<(), String> {
        let frame = frame.min(self.info.len as u64);
        self.pos = frame;
        let at = frame as i64;
        if self.have > 0 && at >= self.start && at < self.start + self.have as i64 {
            return Ok(());
        }
        // Block g holds the frames from (g - 1) * m. The first block of a chunk overlaps the chunk before it,
        // so decoding starts there.
        let g = frame as usize / self.m + 1;
        let chunk = (g - 1) / CHUNK;
        // Reading on is quicker than starting again when this block is already past that point.
        let block = (self.start / self.m as i64 + 1) as usize;
        let ahead = self.have > 0 && at >= self.start && (block >= chunk * CHUNK || g - block < 64);
        if !ahead {
            self.open(chunk.min(self.info.chunks() - 1));
        }
        Ok(())
    }

    pub fn read(&mut self, out: &mut [f32]) -> Result<usize, String> {
        let ch = self.info.chans;
        let want = out.len() / ch;
        let mut done = 0;
        while done < want && self.pos < self.info.len as u64 {
            let at = self.pos as i64;
            if self.have == 0 || at >= self.start + self.have as i64 {
                if !self.advance()? {
                    break;
                }
                continue;
            }
            if at < self.start {
                return Err("KTC blocks out of order".into());
            }
            let from = (at - self.start) as usize;
            let left = (self.info.len as u64 - self.pos) as usize;
            let n = (self.have - from).min(want - done).min(left);
            for (c, b) in self.block.iter().enumerate() {
                for (i, v) in b[from..from + n].iter().enumerate() {
                    out[(done + i) * ch + c] = *v;
                }
            }
            done += n;
            self.pos += n as u64;
        }
        Ok(done)
    }

    pub fn info(&self) -> &Info {
        &self.info
    }
}

/// For Rust callers (tests): leaks nothing, the data is borrowed for the closure.
pub fn with_decoder<T>(data: &[u8], f: impl FnOnce(&mut Decoder) -> T) -> Result<T, String> {
    let data: &'static [u8] = unsafe { std::slice::from_raw_parts(data.as_ptr(), data.len()) };
    let mut d = unsafe { Decoder::new(data)? };
    Ok(f(&mut d))
}

#[no_mangle]
pub unsafe extern "C" fn snail_ktc_open(data: *const u8, len: usize) -> *mut Decoder {
    if data.is_null() || len == 0 {
        return std::ptr::null_mut();
    }
    let data = std::slice::from_raw_parts(data, len);
    match catch_unwind(AssertUnwindSafe(|| Decoder::new(data))) {
        Ok(Ok(d)) => Box::into_raw(Box::new(d)),
        _ => std::ptr::null_mut(),
    }
}

#[no_mangle]
pub unsafe extern "C" fn snail_ktc_close(d: *mut Decoder) {
    if !d.is_null() {
        drop(Box::from_raw(d));
    }
}

#[no_mangle]
pub unsafe extern "C" fn snail_ktc_rate(d: *const Decoder) -> u32 {
    (*d).info.sr
}

#[no_mangle]
pub unsafe extern "C" fn snail_ktc_channels(d: *const Decoder) -> u32 {
    (*d).info.chans as u32
}

#[no_mangle]
pub unsafe extern "C" fn snail_ktc_length(d: *const Decoder) -> u64 {
    (*d).info.len as u64
}

#[no_mangle]
pub unsafe extern "C" fn snail_ktc_seek(d: *mut Decoder, frame: u64) -> i32 {
    match catch_unwind(AssertUnwindSafe(|| (*d).seek(frame))) {
        Ok(Ok(())) => 0,
        _ => -1,
    }
}

#[no_mangle]
pub unsafe extern "C" fn snail_ktc_read(d: *mut Decoder, out: *mut f32, frames: usize) -> i64 {
    let out = std::slice::from_raw_parts_mut(out, frames * (*d).info.chans);
    match catch_unwind(AssertUnwindSafe(|| (*d).read(out))) {
        Ok(Ok(n)) => n as i64,
        _ => -1,
    }
}
