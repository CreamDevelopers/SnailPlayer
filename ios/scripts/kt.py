#!/usr/bin/env python3
"""Packs the tests' KT3 and KT4 files (https://github.com/KEITO00/kt3-format)."""
import json, pathlib, struct, sys

def kt(path, magic, version, media, meta, lyrics=(), audio=b"", vocal=b"", inst=b""):
    meta = dict(meta)
    if audio: meta["audioLen"] = len(audio)
    if vocal or inst: meta["stems"] = {"vocalLen": len(vocal), "instLen": len(inst), "vocalGain": 1, "instGain": 1}
    m = json.dumps(meta, ensure_ascii=False).encode()
    ly = struct.pack("<I", len(lyrics)) + b"".join(struct.pack("<fH", t, len(s.encode())) + s.encode() for t, s in lyrics)
    sparks = struct.pack("<2f", 4, 8)
    head = magic + struct.pack("<BB3xddIIIHII2x", 0, version, 0.0, 0.0, len(m), len(ly), len(media), 0, len(sparks), 0)
    assert len(head) == 48, len(head)
    path.write_bytes(head + m + ly + media + sparks + audio + vocal + inst)

here, out, tone, tone2 = map(pathlib.Path, sys.argv[1:5])
out.mkdir(parents=True, exist_ok=True)
words = [(0.5, "雨あがりの坂道を"), (3, "ゆっくりのぼってく"), (6, "背中でまわる 黒いレコード"), (9, "急がなくても"), (12, "夜はちゃんと 来るから"), (15, "おやすみ かたつむり")]
second = [{"time": t, "text": s} for t, s in [(0.5, "up the hill after the rain"), (3, ""), (6, "a black record turning"), (9, "")]]
loops = [{"start": 2, "end": 6, "crossfadeMs": 100, "name": "サビ"}]
a, b = tone.read_bytes(), tone2.read_bytes()
fx = here / "AppTests/Fixtures"
kt(out / "yoru.kt4", b"KT4", 8, (fx / "evening.mp4").read_bytes(), dict(title="夜の坂道", artist="かたつむり合奏団", album="雨のあと", bpm=96, bpmOffset=0, loops=loops, lyrics2=second), words, audio=a, vocal=b, inst=a)
kt(out / "sora.kt3", b"KT3", 1, a, dict(title="茜色の空", artist="かたつむり合奏団", album="雨のあと", bpm=96), words)
kt(out / "count.kt4", b"KT4", 8, (fx / "count-vp9.mp4").read_bytes(), dict(title="コマ番号", gain=0.5), audio=b)
for f in ["rain.mp3", "rain.lrc", "short.m4a", "plain.flac", "count-h264.mp4"]: (out / f).write_bytes((fx / f).read_bytes())
