#pragma once
#include <stddef.h>
#include <stdint.h>

/// KTC audio, decoded with the reference decoder. The bytes given to open must stay valid until close.
/// One thread at a time per decoder.
typedef struct snail_ktc snail_ktc;

snail_ktc *_Nullable snail_ktc_open(const uint8_t *_Nonnull data, size_t len);
void snail_ktc_close(snail_ktc *_Nullable d);
uint32_t snail_ktc_rate(const snail_ktc *_Nonnull d);
uint32_t snail_ktc_channels(const snail_ktc *_Nonnull d);
uint64_t snail_ktc_length(const snail_ktc *_Nonnull d);
/// Goes to a frame (exact); 0 on success.
int32_t snail_ktc_seek(snail_ktc *_Nonnull d, uint64_t frame);
/// Interleaved samples; returns the frames read, 0 at the end, -1 on damaged data.
int64_t snail_ktc_read(snail_ktc *_Nonnull d, float *_Nonnull out, size_t frames);
