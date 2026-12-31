#pragma once
#include <stddef.h>
#include <stdint.h>

/// VP9 (8 bit, 4:2:0) with libvpx. One thread at a time per decoder.
typedef struct snail_vp9 snail_vp9;

snail_vp9 *_Nullable snail_vp9_open(int threads);
void snail_vp9_close(snail_vp9 *_Nullable d);
/// 1: a picture came out, 0: none did, -1: damaged or unsupported data.
int snail_vp9_decode(snail_vp9 *_Nonnull d, const uint8_t *_Nonnull data, size_t size);
void snail_vp9_size(const snail_vp9 *_Nonnull d, int *_Nonnull width, int *_Nonnull height);
/// 0 when the stream does not say, 1 BT.601, 2 BT.709, 3 BT.2020; and whether luma uses the full range.
void snail_vp9_color(const snail_vp9 *_Nonnull d, int *_Nonnull matrix, int *_Nonnull full);
/// Copies the picture as NV12 (chroma interleaved).
void snail_vp9_copy(const snail_vp9 *_Nonnull d, uint8_t *_Nonnull y, size_t y_stride, uint8_t *_Nonnull uv, size_t uv_stride);
