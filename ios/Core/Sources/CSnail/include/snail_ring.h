#pragma once
#include <stdbool.h>
#include <stdint.h>

/// Audio between the decoder thread (one writer) and the audio thread (one reader): four channels, two stereo parts
/// (the song, or vocals and accompaniment), mixed while reading so that their volumes change at once.
/// Nothing here locks or allocates after creation.
typedef struct snail_ring snail_ring;

snail_ring *_Nullable snail_ring_new(uint32_t frames);
void snail_ring_free(snail_ring *_Nullable r);

// The writer.
uint32_t snail_ring_space(snail_ring *_Nonnull r);
void snail_ring_write(snail_ring *_Nonnull r, const float *_Nonnull four, uint32_t frames);
/// How many frames have been written since creation.
uint64_t snail_ring_written(snail_ring *_Nonnull r);
/// Drops what was written and not yet read.
void snail_ring_flush(snail_ring *_Nonnull r);

// The reader.
/// Returns the frames that were there; the rest is silence. Fades over a few milliseconds around stops and flushes.
uint32_t snail_ring_render(snail_ring *_Nonnull r, float *_Nonnull left, float *_Nonnull right, uint32_t frames);

// Anyone.
void snail_ring_play(snail_ring *_Nonnull r, bool on);
void snail_ring_gains(snail_ring *_Nonnull r, float a, float b);
/// The next frame to be read, and the time (seconds, monotonic) that this was so.
void snail_ring_position(snail_ring *_Nonnull r, uint64_t *_Nonnull frame, double *_Nonnull at);
double snail_now(void);
/// Loudness of what was just played, 0..1: all of it, and the low end.
void snail_ring_level(snail_ring *_Nonnull r, float *_Nonnull all, float *_Nonnull low);
