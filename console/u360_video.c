/* The player's "u360" video imports (managed ConsoleHost.cs, HostVideo): the
 * converted videos (tools/convert_video.py: GameData/video/<key>.m360,
 * "M360", u32 width, height, frames, fps x 1000, the stream's offset, then an
 * MPEG-1 video elementary stream at 640x360) decoded natively by pl_mpeg
 * (third_party/pl_mpeg, MIT). The engine asks for a frame by its index as the
 * video's clock reaches it: the frames up to it are decoded in order on the
 * game's thread (a P frame needs the one before), the last converted to RGBA
 * into the guest's pixels. The file is read through the runtime's file calls
 * in 128 KB pieces (pl_mpeg's buffer; newlib's FILE reads go to the USB drive
 * a KB at a time). A frame at or before the one shown starts the stream over.
 * gnu99, as the console build compiles the player's C. */
#include "w2c2_base.h"
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "srt.h"
#include "srt_plat.h"
#include "player.h"
#include "u360_host.h"

#define PLM_NO_STDIO
#define PL_MPEG_IMPLEMENTATION
#include "third_party/pl_mpeg/pl_mpeg.h"

int srt_mem_ok(U32 ptr, U32 len);
U8* srt_mem_ptr(U32 ptr);

enum { VIDEO_MAX = 4, VIDEO_HEADER = 24 };

typedef struct u360_video {
    srt_file* f;
    plm_buffer_t* buf;
    plm_video_t* v;
    srt_u64 base;     /* the stream's offset in the file */
    srt_u64 pos;      /* the file's read position */
    int w, h, frames;
    int next;         /* the index of the next frame the decoder gives */
    plm_frame_t* last;
} u360_video;

static u360_video videos[VIDEO_MAX];

static U32 get_u32(const U8* p) { return (U32)p[0] | ((U32)p[1] << 8) | ((U32)p[2] << 16) | ((U32)p[3] << 24); }
static void put_u32(U8* p, U32 u) { p[0] = (U8)u; p[1] = (U8)(u >> 8); p[2] = (U8)(u >> 16); p[3] = (U8)(u >> 24); }

static void load_cb(plm_buffer_t* self, void* user) {
    u360_video* s = (u360_video*)user;
    size_t want, got = 0;
    if (self->discard_read_bytes) plm_buffer_discard_read_bytes(self);
    want = self->capacity - self->length;
    if (want > 0 && srt_plat_read(s->f, self->bytes + self->length, want, &got) != 0) got = 0;
    self->length += got;
    s->pos += got;
    if (got == 0) self->has_ended = TRUE;
}

static void seek_cb(plm_buffer_t* self, size_t offset, void* user) {
    u360_video* s = (u360_video*)user;
    srt_u64 at = 0;
    (void)self;
    if (srt_plat_seek(s->f, (srt_i64)(s->base + offset), SRT_SEEK_SET, &at) == 0) s->pos = at;
}

static size_t tell_cb(plm_buffer_t* self, void* user) {
    u360_video* s = (u360_video*)user;
    (void)self;
    return (size_t)(s->pos - s->base);
}

static void close_one(u360_video* s) {
    if (s->v != NULL) plm_video_destroy(s->v);   /* destroys its buffer too */
    else if (s->buf != NULL) plm_buffer_destroy(s->buf);
    if (s->f != NULL) srt_plat_close(s->f);
    memset(s, 0, sizeof(*s));
}

/* A frame as opaque RGBA (BT.601, the numbers of plm_frame_to_rgba). pl_mpeg's own leaves the alpha bytes as they were,
 * 0 in the guest's new array: every video was drawn wholly transparent (the Devolver logo black through run 16), where
 * the PC previews' ffmpeg writes 255. A pixel is one 32-bit store. */
static U32 rgba_pixel(int y, int r, int g, int b) {
    r += y; g = y - g; b += y;
    if ((unsigned)r > 255u) r = r < 0 ? 0 : 255;
    if ((unsigned)g > 255u) g = g < 0 ? 0 : 255;
    if ((unsigned)b > 255u) b = b < 0 ? 0 : 255;
#if defined(__BYTE_ORDER__) && __BYTE_ORDER__ == __ORDER_BIG_ENDIAN__
    return ((U32)r << 24) | ((U32)g << 16) | ((U32)b << 8) | 255u;
#else
    return (U32)r | ((U32)g << 8) | ((U32)b << 16) | 0xFF000000u;
#endif
}
static void frame_rgba(const plm_frame_t* f, U8* dest, int stride) {
    int cols = (int)f->width >> 1, rows = (int)f->height >> 1, yw = (int)f->y.width, cw = (int)f->cb.width, row, col;
    for (row = 0; row < rows; row++) {
        const U8 *y0 = f->y.data + row * 2 * yw, *y1 = y0 + yw, *crp = f->cr.data + row * cw, *cbp = f->cb.data + row * cw;
        U8 *d0 = dest + row * 2 * stride, *d1 = d0 + stride;
        for (col = 0; col < cols; col++, y0 += 2, y1 += 2, d0 += 8, d1 += 8) {
            int cr = crp[col] - 128, cb = cbp[col] - 128;
            int r = (cr * 104597) >> 16, g = (cb * 25674 + cr * 53278) >> 16, b = (cb * 132201) >> 16;
            /* (the guest's array: on a word boundary) */
            ((U32*)d0)[0] = rgba_pixel(((y0[0] - 16) * 76309) >> 16, r, g, b);
            ((U32*)d0)[1] = rgba_pixel(((y0[1] - 16) * 76309) >> 16, r, g, b);
            ((U32*)d1)[0] = rgba_pixel(((y1[0] - 16) * 76309) >> 16, r, g, b);
            ((U32*)d1)[1] = rgba_pixel(((y1[1] - 16) * 76309) >> 16, r, g, b);
        }
    }
}

/* video_open(path, length, info): a converted video's handle, or -1; info gets width, height, frames, fps x 1000.
 * The guest's "/" is the runtime's root folder (as ogg_open's clips). */
U32 i4_u36010_videoX5Fopen(wasmModuleInstance* inst, U32 path, U32 len, U32 info) {
    char full[1024];
    const char* root = u360_ogg_root_dir();
    size_t rl = strlen(root);
    U8 head[VIDEO_HEADER];
    size_t got = 0;
    srt_u64 at = 0;
    int h;
    u360_video* s;
    (void)inst;
    if (len == 0 || rl + len + 2 > sizeof(full) || !srt_mem_ok(path, len) || !srt_mem_ok(info, 16)) return (U32)-1;
    for (h = 0; h < VIDEO_MAX && videos[h].f != NULL; h++) {
    }
    if (h == VIDEO_MAX) return (U32)-1;
    s = &videos[h];
    memcpy(full, root, rl);
    if (rl > 0 && full[rl - 1] == '/' && srt_mem_ptr(path)[0] == '/') rl--;
    memcpy(full + rl, srt_mem_ptr(path), len);
    full[rl + len] = 0;
    if (srt_plat_open(full, SRT_OPEN_READ, &s->f) != 0) { s->f = NULL; return (U32)-1; }
    if (srt_plat_read(s->f, head, VIDEO_HEADER, &got) != 0 || got != VIDEO_HEADER || memcmp(head, "M360", 4) != 0) {
        close_one(s);
        return (U32)-1;
    }
    s->w = (int)get_u32(head + 4);
    s->h = (int)get_u32(head + 8);
    s->frames = (int)get_u32(head + 12);
    s->base = get_u32(head + 20);
    if (srt_plat_seek(s->f, (srt_i64)s->base, SRT_SEEK_SET, &at) != 0) { close_one(s); return (U32)-1; }
    s->pos = at;
    s->buf = plm_buffer_create_with_callbacks(load_cb, seek_cb, tell_cb, 0, s);
    s->v = s->buf != NULL ? plm_video_create_with_buffer(s->buf, 1) : NULL;
    if (s->v == NULL) { close_one(s); return (U32)-1; }
    s->next = 0;
    s->last = NULL;
    put_u32(srt_mem_ptr(info), (U32)s->w);
    put_u32(srt_mem_ptr(info) + 4, (U32)s->h);
    put_u32(srt_mem_ptr(info) + 8, (U32)s->frames);
    put_u32(srt_mem_ptr(info) + 12, get_u32(head + 16));
    return (U32)h;
}

/* video_frame(handle, index, rgba): frame index as width x height RGBA (top row first) into rgba; 1, or 0 when the
 * stream has no such frame (the last one decoded stays in rgba). */
U32 i4_u36011_videoX5Fframe(wasmModuleInstance* inst, U32 h, U32 index, U32 rgba) {
    u360_video* s;
    int want = (int)index;
    (void)inst;
    if (h >= VIDEO_MAX || videos[h].v == NULL) return 0;
    s = &videos[h];
    if (!srt_mem_ok(rgba, (U32)(s->w * s->h * 4))) return 0;
    if (want < s->next - 1 || (want == s->next - 1 && s->last == NULL)) {
        plm_video_rewind(s->v);
        s->next = 0;
        s->last = NULL;
    }
    while (s->next <= want) {
        plm_frame_t* f = plm_video_decode(s->v);
        if (f == NULL) break;
        s->last = f;
        s->next++;
    }
    if (s->last == NULL) return 0;
    frame_rgba(s->last, srt_mem_ptr(rgba), s->w * 4);
    return s->next - 1 == want ? 1 : 0;
}

void i4_u36011_videoX5Fclose(wasmModuleInstance* inst, U32 h) {
    (void)inst;
    if (h < VIDEO_MAX && videos[h].f != NULL) close_one(&videos[h]);
}
