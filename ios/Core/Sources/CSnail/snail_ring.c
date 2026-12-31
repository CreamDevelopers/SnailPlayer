#include "snail_ring.h"

#include <math.h>
#include <stdatomic.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>

enum { CH = 4, FADE = 256 };

struct snail_ring {
    float *data;
    uint64_t cap;
    _Atomic uint64_t w, r;
    _Atomic uint64_t flush_to;  // the reader goes here first (never back)
    _Atomic bool play;
    _Atomic float ga, gb, level, low;
    // position and its time, written by the reader only
    _Atomic uint32_t seq;
    _Atomic uint64_t pos_frame;
    _Atomic double pos_at;
    // the reader's own
    float env, a, b, lp;
    float last_l, last_r, tail_l, tail_r;
    uint32_t tail;
};

double snail_now(void) {
#ifdef __APPLE__
    return (double)clock_gettime_nsec_np(CLOCK_UPTIME_RAW) * 1e-9;
#else
    struct timespec t;
    clock_gettime(CLOCK_MONOTONIC, &t);
    return (double)t.tv_sec + (double)t.tv_nsec * 1e-9;
#endif
}

snail_ring *snail_ring_new(uint32_t frames) {
    snail_ring *r = calloc(1, sizeof *r);
    if (!r) return NULL;
    r->cap = frames;
    r->data = calloc((size_t)frames * CH, sizeof(float));
    if (!r->data) {
        free(r);
        return NULL;
    }
    atomic_init(&r->ga, 1.0f);
    atomic_init(&r->gb, 1.0f);
    r->a = r->b = 1;
    return r;
}

void snail_ring_free(snail_ring *r) {
    if (!r) return;
    free(r->data);
    free(r);
}

static uint64_t max64(uint64_t a, uint64_t b) { return a > b ? a : b; }

uint32_t snail_ring_space(snail_ring *r) {
    uint64_t from = max64(atomic_load_explicit(&r->r, memory_order_acquire), atomic_load_explicit(&r->flush_to, memory_order_relaxed));
    return (uint32_t)(r->cap - (atomic_load_explicit(&r->w, memory_order_relaxed) - from));
}

void snail_ring_write(snail_ring *r, const float *four, uint32_t frames) {
    uint64_t w = atomic_load_explicit(&r->w, memory_order_relaxed);
    uint32_t done = 0;
    while (done < frames) {
        uint64_t at = (w + done) % r->cap;
        uint32_t n = frames - done;
        if (n > r->cap - at) n = (uint32_t)(r->cap - at);
        memcpy(r->data + at * CH, four + (size_t)done * CH, (size_t)n * CH * sizeof(float));
        done += n;
    }
    atomic_store_explicit(&r->w, w + frames, memory_order_release);
}

uint64_t snail_ring_written(snail_ring *r) { return atomic_load_explicit(&r->w, memory_order_acquire); }

void snail_ring_flush(snail_ring *r) {
    atomic_store_explicit(&r->flush_to, atomic_load_explicit(&r->w, memory_order_relaxed), memory_order_release);
}

void snail_ring_play(snail_ring *r, bool on) { atomic_store_explicit(&r->play, on, memory_order_release); }

void snail_ring_gains(snail_ring *r, float a, float b) {
    atomic_store_explicit(&r->ga, a, memory_order_relaxed);
    atomic_store_explicit(&r->gb, b, memory_order_relaxed);
}

static void mark(snail_ring *r, uint64_t frame) {
    uint32_t s = atomic_load_explicit(&r->seq, memory_order_relaxed);
    atomic_store_explicit(&r->seq, s + 1, memory_order_relaxed);
    atomic_thread_fence(memory_order_release);
    atomic_store_explicit(&r->pos_frame, frame, memory_order_relaxed);
    atomic_store_explicit(&r->pos_at, snail_now(), memory_order_relaxed);
    atomic_store_explicit(&r->seq, s + 2, memory_order_release);
}

void snail_ring_position(snail_ring *r, uint64_t *frame, double *at) {
    for (;;) {
        uint32_t s = atomic_load_explicit(&r->seq, memory_order_acquire);
        *frame = atomic_load_explicit(&r->pos_frame, memory_order_relaxed);
        *at = atomic_load_explicit(&r->pos_at, memory_order_relaxed);
        atomic_thread_fence(memory_order_acquire);
        if (!(s & 1) && s == atomic_load_explicit(&r->seq, memory_order_relaxed)) break;
    }
    // A flush the reader has not seen yet (it may be asleep).
    uint64_t f = atomic_load_explicit(&r->flush_to, memory_order_acquire);
    if (*frame < f) *frame = f;
}

void snail_ring_level(snail_ring *r, float *all, float *low) {
    *all = atomic_load_explicit(&r->level, memory_order_relaxed);
    *low = atomic_load_explicit(&r->low, memory_order_relaxed);
}

uint32_t snail_ring_render(snail_ring *r, float *left, float *right, uint32_t frames) {
    uint64_t at = atomic_load_explicit(&r->r, memory_order_relaxed);
    const uint64_t to = atomic_load_explicit(&r->flush_to, memory_order_acquire);
    if (at < to) {
        // What was playing dies away under the new music instead of stopping with a click.
        at = to;
        r->tail_l = r->last_l;
        r->tail_r = r->last_r;
        r->tail = FADE;
        r->env = 0;
    }
    mark(r, at);
    const uint64_t have = atomic_load_explicit(&r->w, memory_order_acquire) - at;
    const bool play = atomic_load_explicit(&r->play, memory_order_acquire);
    const float ga = atomic_load_explicit(&r->ga, memory_order_relaxed), gb = atomic_load_explicit(&r->gb, memory_order_relaxed);
    uint32_t n = 0;
    float sum = 0, sum_low = 0;
    for (uint32_t i = 0; i < frames; ++i) {
        float l = 0, rr = 0;
        const bool moving = n < have && (play || r->env > 0);
        if (moving) {
            r->env += play ? 1.0f / FADE : -1.0f / FADE;
            if (r->env > 1) r->env = 1;
            if (r->env < 0) r->env = 0;
            r->a += (ga - r->a) * 0.002f;
            r->b += (gb - r->b) * 0.002f;
            const float *s = r->data + ((at + n) % r->cap) * CH;
            l = (s[0] * r->a + s[2] * r->b) * r->env;
            rr = (s[1] * r->a + s[3] * r->b) * r->env;
            ++n;
        } else if (n >= have) {
            r->env = 0;  // comes back gently after a gap
            if (r->tail == 0 && (r->last_l != 0 || r->last_r != 0)) {
                r->tail_l = r->last_l;
                r->tail_r = r->last_r;
                r->tail = FADE;
            }
        }
        r->last_l = l;
        r->last_r = rr;
        if (r->tail > 0) {
            const float k = (float)r->tail / FADE;
            l += r->tail_l * k * k;
            rr += r->tail_r * k * k;
            --r->tail;
        }
        left[i] = l;
        right[i] = rr;
        const float m = (l + rr) * 0.5f;
        r->lp += (m - r->lp) * 0.02f;  // below about 150 Hz
        sum += m * m;
        sum_low += r->lp * r->lp;
    }
    atomic_store_explicit(&r->r, at + n, memory_order_release);
    if (frames) {
        atomic_store_explicit(&r->level, fminf(1, sqrtf(sum / (float)frames) * 3), memory_order_relaxed);
        atomic_store_explicit(&r->low, fminf(1, sqrtf(sum_low / (float)frames) * 5), memory_order_relaxed);
    }
    return n;
}
