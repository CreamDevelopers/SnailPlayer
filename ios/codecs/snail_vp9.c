#include "snail_vp9.h"

#include <stdlib.h>
#include <string.h>

#include "vpx/vp8dx.h"
#include "vpx/vpx_decoder.h"

struct snail_vp9 {
    vpx_codec_ctx_t ctx;
    const vpx_image_t *img;  // the decoder's, until the next decode
};

snail_vp9 *snail_vp9_open(int threads) {
    snail_vp9 *d = calloc(1, sizeof *d);
    if (!d) return NULL;
    vpx_codec_dec_cfg_t cfg = {0};
    cfg.threads = (unsigned)(threads < 1 ? 1 : threads);
    if (vpx_codec_dec_init(&d->ctx, vpx_codec_vp9_dx(), &cfg, 0) != VPX_CODEC_OK) {
        free(d);
        return NULL;
    }
    vpx_codec_control(&d->ctx, VP9D_SET_ROW_MT, 1);
    return d;
}

void snail_vp9_close(snail_vp9 *d) {
    if (!d) return;
    vpx_codec_destroy(&d->ctx);
    free(d);
}

int snail_vp9_decode(snail_vp9 *d, const uint8_t *data, size_t size) {
    d->img = NULL;
    if (size == 0 || size > 0x7fffffff) return -1;
    if (vpx_codec_decode(&d->ctx, data, (unsigned)size, NULL, 0) != VPX_CODEC_OK) return -1;
    vpx_codec_iter_t it = NULL;
    for (vpx_image_t *i; (i = vpx_codec_get_frame(&d->ctx, &it));) d->img = i;
    if (!d->img) return 0;
    if (d->img->fmt != VPX_IMG_FMT_I420 || d->img->d_w == 0 || d->img->d_h == 0) {
        d->img = NULL;
        return -1;
    }
    return 1;
}

void snail_vp9_size(const snail_vp9 *d, int *width, int *height) {
    *width = d->img ? (int)d->img->d_w : 0;
    *height = d->img ? (int)d->img->d_h : 0;
}

void snail_vp9_color(const snail_vp9 *d, int *matrix, int *full) {
    *matrix = 0;
    *full = 0;
    if (!d->img) return;
    switch (d->img->cs) {
        case VPX_CS_BT_601:
        case VPX_CS_SMPTE_170: *matrix = 1; break;
        case VPX_CS_BT_709: *matrix = 2; break;
        case VPX_CS_BT_2020: *matrix = 3; break;
        default: break;
    }
    *full = d->img->range == VPX_CR_FULL_RANGE;
}

void snail_vp9_copy(const snail_vp9 *d, uint8_t *y, size_t y_stride, uint8_t *uv, size_t uv_stride) {
    const vpx_image_t *i = d->img;
    if (!i) return;
    const size_t w = i->d_w, h = i->d_h, cw = (w + 1) / 2, ch = (h + 1) / 2;
    for (size_t r = 0; r < h; ++r) memcpy(y + r * y_stride, i->planes[VPX_PLANE_Y] + (ptrdiff_t)r * i->stride[VPX_PLANE_Y], w);
    for (size_t r = 0; r < ch; ++r) {
        const uint8_t *restrict u = i->planes[VPX_PLANE_U] + (ptrdiff_t)r * i->stride[VPX_PLANE_U];
        const uint8_t *restrict v = i->planes[VPX_PLANE_V] + (ptrdiff_t)r * i->stride[VPX_PLANE_V];
        uint8_t *restrict o = uv + r * uv_stride;
        for (size_t c = 0; c < cw; ++c) {
            o[c * 2] = u[c];
            o[c * 2 + 1] = v[c];
        }
    }
}
