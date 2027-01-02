/* The loading screen kept moving (Cult of the Lamb's MMTransition: a black image over everything, the loading icon and
 * the picture on it).
 *
 * The game marks its frames that show it (ConsoleHost.LoadingScreen): the black image's item (u360_frame.cover), which
 * hides everything drawn before it, and the items that move by themselves (u360_frame.spins: the icon's ring, at the
 * steady speed the game turns it at, and the noises that run through the ring's and the crown's glow). The host keeps a copy of the black image and what lies on it, a "shot", and draws it on a
 * thread of its own at every vblank with those where the clock says they are, whatever the game's thread is busy
 * with (reads, a scene's Awakes and Starts, a full collection). The game's own frames move by the same clock, so the
 * two can follow each other without a jump.
 *
 * C, no platform calls: the console's host (xsdk/main.cpp) and the PC's (host_native.c, which checks it). */
#ifndef U360_SHOT_H
#define U360_SHOT_H
#include <math.h>
#include <stdlib.h>
#include <string.h>
#include "u360_host.h"

/* The loading screen draws under ten items and a few hundred vertices; other overlays above it come along. */
#define U360_SHOT_ITEMS 96
#define U360_SHOT_VERTICES 3072
#define U360_SHOT_FX 8
#define U360_SHOT_FN static __attribute__((unused))

typedef struct u360_shot {
    u360_view view;
    unsigned item_count, vertex_count, fx_count, spin_count;
    u360_item items[U360_SHOT_ITEMS];
    u360_vertex vertices[U360_SHOT_VERTICES]; /* as the game gave them, at at_ms */
    u360_vertex turned[U360_SHOT_VERTICES];   /* as drawn */
    u360_fx fx[U360_SHOT_FX], fx_moved[U360_SHOT_FX];
    u360_spin spins[U360_SPINS];              /* .item: the shot's */
    double at_ms;                             /* the host's clock when all stood as given */
} u360_shot;

/* The vertices of one item turned about (x, y) by its speed times ms. */
static void u360_spin_turn(u360_vertex* dst, const u360_vertex* src, unsigned count, const u360_spin* s, double ms) {
    double turn = (double)s->rate * ms / 360000.0;   /* in turns: kept small, the clock's ms run to millions */
    float a = (float)((turn - floor(turn)) * 6.283185307179586), c = cosf(a), n = sinf(a);
    unsigned k;
    for (k = 0; k < count; k++) {
        float x = src[k].x - s->x, y = src[k].y - s->y;
        dst[k] = src[k];
        dst[k].x = s->x + x * c - y * n;
        dst[k].y = s->y + x * n + y * c;
    }
}

/* A particle item's scrolling noises ms further. */
static void u360_spin_scroll(u360_fx* dst, const u360_fx* src, const u360_spin* s, double ms) {
    static const int at[4] = { 6, 7, 10, 11 };
    int k;
    *dst = *src;
    for (k = 0; k < 4; k++) {
        double v = (double)src->v[at[k]] + (double)s->scroll[k] * ms / 1000.0;
        dst->v[at[k]] = (float)(v - floor(v));
    }
}

/* A frame's own moving items ms further, in place (the frame's copy of its vertices, items and particle values). */
U360_SHOT_FN void u360_frame_turn(u360_vertex* vertices, u360_item* items, u360_fx* fx, const u360_frame* f, double ms) {
    unsigned k;
    for (k = 0; k < f->spin_count; k++) {
        u360_item* it = &items[f->spins[k].item];
        if (f->spins[k].item >= f->item_count) continue;
        if (it->mode == 52 && it->block < f->fx_count) u360_spin_scroll(fx + it->block, fx + it->block, &f->spins[k], ms);
        if (f->spins[k].rate == 0.0f || it->first + it->count > f->vertex_count) continue;
        u360_spin_turn(vertices + it->first, vertices + it->first, it->count, &f->spins[k], ms);
        it->x0 = 1.0f; it->x1 = 0.0f;   /* its screen box: not worked out */
    }
}

/* The loading screen of a frame, its black image and what is over it. 0: it has none that can be kept (s as it was);
 * 1: kept; 2: kept, and the frame draws nothing else. now_ms: the host's clock. */
U360_SHOT_FN int u360_shot_take(u360_shot* s, const u360_frame* f, double now_ms) {
    unsigned c = f->cover, v, i, k, n, verts = 0, nfx = 0;
    const u360_view* view = NULL;
    int alone = 1;
    if (c == 0 || --c >= f->item_count) return 0;
    for (v = f->view_count; v-- > 0;)
        if (c >= f->views[v].first_item && c < f->views[v].first_item + f->views[v].items) { view = &f->views[v]; break; }
    if (!view || view->target != 0 || view->first_item + view->items > f->item_count) return 0;
    for (k = 0; k < f->view_count; k++) {
        if (k > v && f->views[k].items) return 0;   /* something drawn after it that isn't over it in its own view */
        if (k < v && f->views[k].items) alone = 0;
    }
    if (c > view->first_item) alone = 0;
    n = view->first_item + view->items - c;
    if (n > U360_SHOT_ITEMS) return 0;
    for (i = 0; i < n; i++) {
        const u360_item* it = &f->items[c + i];
        if (it->mesh || (it->mode >= 40 && it->mode <= 50 && it->mode != 49) || it->mode >= 53) return 0;   /* 3D; the room's light, the paper */
        if (it->texture >= U360_RT_BASE) return 0;   /* a render texture's picture is only this frame's */
        if (it->first + it->count > f->vertex_count) return 0;
        verts += it->count;
        if (it->mode == 52) nfx++;
    }
    if (verts > U360_SHOT_VERTICES || nfx > U360_SHOT_FX) return 0;
    s->view = *view;
    s->view.clear = 3u;   /* what the black image covers is not drawn */
    s->view.r = s->view.g = s->view.b = 0.0f;
    s->view.a = 1.0f;
    s->view.first_item = 0;
    s->view.items = n;
    s->item_count = n;
    s->vertex_count = s->fx_count = s->spin_count = 0;
    for (i = 0; i < n; i++) {
        const u360_item* it = &f->items[c + i];
        s->items[i] = *it;
        s->items[i].first = s->vertex_count;
        memcpy(s->vertices + s->vertex_count, f->vertices + it->first, it->count * sizeof(u360_vertex));
        s->vertex_count += it->count;
        if (it->mode == 52 && it->block < f->fx_count) {
            s->items[i].block = s->fx_count;
            s->fx[s->fx_count++] = f->fx[it->block];
        }
    }
    for (k = 0; k < f->spin_count && s->spin_count < U360_SPINS; k++) {
        if (f->spins[k].item < c || f->spins[k].item >= c + n) continue;
        s->spins[s->spin_count] = f->spins[k];
        s->spins[s->spin_count].item -= c;
        s->items[s->spins[s->spin_count].item].x0 = 1.0f;   /* its screen box: not worked out */
        s->items[s->spins[s->spin_count].item].x1 = 0.0f;
        s->spin_count++;
    }
    memcpy(s->turned, s->vertices, s->vertex_count * sizeof(u360_vertex));
    memcpy(s->fx_moved, s->fx, sizeof(s->fx));
    s->at_ms = now_ms - f->spin_age_ms;
    return alone ? 2 : 1;
}

/* The shot as a frame at now_ms (its pointers into the shot: valid until the next call). */
U360_SHOT_FN void u360_shot_frame(u360_shot* s, double now_ms, u360_frame* out) {
    unsigned k;
    for (k = 0; k < s->spin_count; k++) {
        const u360_item* it = &s->items[s->spins[k].item];
        if (it->mode == 52 && it->block < s->fx_count) u360_spin_scroll(s->fx_moved + it->block, s->fx + it->block, &s->spins[k], now_ms - s->at_ms);
        if (s->spins[k].rate != 0.0f) u360_spin_turn(s->turned + it->first, s->vertices + it->first, it->count, &s->spins[k], now_ms - s->at_ms);
    }
    memset(out, 0, sizeof(*out));
    out->views = &s->view;
    out->view_count = 1;
    out->items = s->items;
    out->item_count = s->item_count;
    out->vertices = s->turned;
    out->vertex_count = s->vertex_count;
    out->fx = s->fx_moved;
    out->fx_count = s->fx_count;
    out->loading = 0x80000000u;
}

/* Whether a frame shows nothing but black: its views cleared to it, only plain pictures whose every corner is tinted
 * black. (The boot, the moments between the logos and the load of the title draw so.) */
U360_SHOT_FN int u360_frame_black(const u360_frame* f) {
    unsigned k, i;
    for (k = 0; k < f->view_count; k++) {
        const u360_view* v = &f->views[k];
        if (v->target != 0 || ((v->clear & 1u) && (v->r > 0.0f || v->g > 0.0f || v->b > 0.0f))) return 0;
    }
    if (f->item_count > 32) return 0;
    for (k = 0; k < f->item_count; k++) {
        const u360_item* it = &f->items[k];
        if (it->mesh || it->mode != 0 || it->first + it->count > f->vertex_count) return 0;
        for (i = it->first; i < it->first + it->count; i++) {
            const unsigned char* c = f->vertices[i].color;
            if (c[0] | c[1] | c[2]) return 0;
        }
    }
    return 1;
}

/* GameData/BOOT.SHOT: the game's loading icon kept in a file, which the console shows from its start until the title's
 * scene whenever the game has drawn only black for a while (run 17: 31 s before the first logo, 13 s before the title).
 * Made on the PC from the player's game (host_native, U360_BOOT_SHOT). 'CSHT', version, items, vertices, particle values, moving items, textures; then the view, those, each
 * as little-endian words (a vertex's colours as bytes), and the textures' keys, U360_SHOT_KEY bytes each. Its textures
 * are numbered from 0: the host's own ids. */
#define U360_SHOT_KEY 96
static unsigned u360_shot_le(const unsigned char* p) { return p[0] | (unsigned)p[1] << 8 | (unsigned)p[2] << 16 | (unsigned)p[3] << 24; }
/* The file's bytes into s; keys: where the textures' keys lie in it. Their number, or -1 (not such a file). */
U360_SHOT_FN int u360_shot_load(u360_shot* s, const unsigned char* p, size_t size, const char** keys) {
    unsigned n[5], k, words;
    size_t need = 28;
    if (size < need || memcmp(p, "CSHT", 4) != 0 || u360_shot_le(p + 4) != 1) return -1;
    for (k = 0; k < 5; k++) n[k] = u360_shot_le(p + 8 + 4 * k);
    if (n[0] > U360_SHOT_ITEMS || n[1] > U360_SHOT_VERTICES || n[2] > U360_SHOT_FX || n[3] > U360_SPINS || n[4] > U360_HOST_TEXTURES) return -1;
    need += sizeof(u360_view) + n[0] * sizeof(u360_item) + n[1] * sizeof(u360_vertex) + n[2] * sizeof(u360_fx) + n[3] * sizeof(u360_spin) + n[4] * U360_SHOT_KEY;
    if (size != need) return -1;
    p += 28;
#define U360_SHOT_WORDS(to, bytes) \
    for (words = (unsigned)((bytes) / 4), k = 0; k < words; k++, p += 4) { unsigned w = u360_shot_le(p); memcpy((unsigned char*)(to) + 4 * k, &w, 4); }
    U360_SHOT_WORDS(&s->view, sizeof(u360_view))
    U360_SHOT_WORDS(s->items, n[0] * sizeof(u360_item))
    {
        const unsigned char* v = p;
        U360_SHOT_WORDS(s->vertices, n[1] * sizeof(u360_vertex))
        for (k = 0; k < n[1]; k++) memcpy(s->vertices[k].color, v + k * sizeof(u360_vertex) + 16, 8);
    }
    U360_SHOT_WORDS(s->fx, n[2] * sizeof(u360_fx))
    U360_SHOT_WORDS(s->spins, n[3] * sizeof(u360_spin))
#undef U360_SHOT_WORDS
    s->item_count = n[0];
    s->vertex_count = n[1];
    s->fx_count = n[2];
    s->spin_count = n[3];
    for (k = 0; k < n[0]; k++) if (s->items[k].first + s->items[k].count > n[1]) return -1;
    for (k = 0; k < n[3]; k++) if (s->spins[k].item >= n[0]) return -1;
    for (k = 0; k < n[4]; k++) if (p[k * U360_SHOT_KEY + U360_SHOT_KEY - 1] != 0) return -1;
    if (s->view.items != n[0] || s->view.first_item != 0) return -1;
    memcpy(s->turned, s->vertices, n[1] * sizeof(u360_vertex));
    memcpy(s->fx_moved, s->fx, sizeof(s->fx));
    *keys = (const char*)p;
    return (int)n[4];
}
#endif
