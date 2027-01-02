/* The translated player (work/managed/c) as a headless PC program: the
 * console build's code path without the console. It checks what the XEX
 * would get each frame (the draw list's structure, textures, audio) and
 * logs the player's output.
 *
 *   host_native [--root DIR] [--frames N] [--memory MB] [--audio-out F.wav] [-- player args...]
 *
 * --root (default ".") is mounted as the player's "/"; the player's own
 * arguments follow "--" (default: run --console 1 --data /work/GameData
 * --save /work/managed/save_native). Build: tools/build_console.py --native. */
#include <math.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>
#include "u360_host.h"
#include "u360_shot.h"
#ifdef U360_LHS_SIM
unsigned long long u360_libm_calls[4];   /* w2c2_base.h: the console's library rounding and divides, counted */
#endif

static long frames_left = 3600, frame_no;

#ifdef U360_COVERAGE
/* host_native_cov (build_console.py --coverage): each translated function's calls and the frame of its first, written
   to U360_COVERAGE_OUT (default coverage.bin) every 600 frames and at the end: pairs of little-endian u32 by index fN
   (tools/coverage.py reads them). */
#define U360_COV_MAX (1u << 19)
unsigned u360_cov[U360_COV_MAX], u360_cov_first[U360_COV_MAX], u360_cov_frame;
static void cov_write(void) {
    const char* path = getenv("U360_COVERAGE_OUT");
    FILE* f = fopen(path && *path ? path : "coverage.bin", "wb");
    unsigned i;
    if (!f) return;
    for (i = 0; i < U360_COV_MAX; i++) {
        fwrite(&u360_cov[i], 4, 1, f);
        fwrite(&u360_cov_first[i], 4, 1, f);
    }
    fclose(f);
}
#endif
static unsigned long draw_items, draw_vertices, draw_vertices3d, draw_meshes3d, views_seen, bad_lists, textures_files, textures_pixels;
/* Render texture passes that go on with what the target held, as xsdk/main.cpp begins them: a camera back on a target drawn
 * earlier in the frame, after another target's pass, not clearing all of its colour (the room's Camera Ui Global). */
static unsigned long rt_resumes;
static unsigned long audio_frames;
static FILE* wav;
static clock_t started;
static unsigned long loading_frames;   /* frames marked the loading screen (the console's host draws these again during a hold-up) */

/* U360_TRACE_TEX=<ctex dir>: the textures each frame draws and what they
 * cost the console (their .ctx sizes, runtime ones at 4 bytes a pixel), with
 * how much of that only items wholly off their view draw. A line when a
 * texture is first drawn, and one when the frame's set changes by a MB. */
#define TRACE_IDS 65536
static const char* trace_dir;
static char* tex_key[TRACE_IDS];
static long tex_bytes[TRACE_IDS];          /* -1 not known yet */
static unsigned char tex_seen[TRACE_IDS];  /* drawn before */
static long tex_on_frame[TRACE_IDS], tex_any_frame[TRACE_IDS];
static long trace_last_total = -1;

/* U360_TRACE_DRAWN=<file>: for tools/texture_cache_sim.py, a line a drawn frame ("F frame loading id id ...":
 * the textures its items sample, once each), each read-ahead ask ("A frame id wanted"), each texture named or
 * given pixels ("K id key", "P id") and the scene read-ahead's marks ("S frame begin"). */
static FILE* drawn_trace;
static unsigned long gc_decommits, gc_commits;   /* the collector's pages given back and taken again (calls) */
static long drawn_mark[TRACE_IDS];
/* The most screen pixels a unit of each texture's u and of its v was drawn across ("D id du dv" lines at the end: over
 * the page's width and height, the screen pixels a texel covered at most; tools/texture_density.py). */
static float drawn_du[TRACE_IDS], drawn_dv[TRACE_IDS];

static void drawn_density(const u360_frame* f, const u360_item* it) {
    const u360_vertex* v = f->vertices + it->first;
    unsigned t, n = it->count / 3;
    if (n > 20) n = 3;   /* a mesh: one transform for all of it */
    for (t = 0; t < n; t++, v += 3) {
        double e1x = v[1].x - v[0].x, e1y = v[1].y - v[0].y, e2x = v[2].x - v[0].x, e2y = v[2].y - v[0].y;
        double d1u = v[1].u - v[0].u, d1v = v[1].v - v[0].v, d2u = v[2].u - v[0].u, d2v = v[2].v - v[0].v;
        double det = d1u * d2v - d1v * d2u, jxu, jyu, jxv, jyv, su, sv;
        if (det > -1e-12 && det < 1e-12) continue;
        jxu = (e1x * d2v - e2x * d1v) / det;
        jyu = (e1y * d2v - e2y * d1v) / det;
        jxv = (e2x * d1u - e1x * d2u) / det;
        jyv = (e2y * d1u - e1y * d2u) / det;
        su = sqrt(jxu * jxu + jyu * jyu);
        sv = sqrt(jxv * jxv + jyv * jyv);
        if (su > drawn_du[it->texture]) drawn_du[it->texture] = (float)su;
        if (sv > drawn_dv[it->texture]) drawn_dv[it->texture] = (float)sv;
    }
}

/* U360_FRAME_MS=n: each frame takes at least n ms, as on the console (its
 * frame step and audio step follow the clock, so the game runs differently). */
static long frame_ms;
static clock_t frame_start;

static long tex_cost(int id) {
    if (tex_bytes[id] < 0 && tex_key[id] && trace_dir) {
        char path[1024];
        FILE* f;
        snprintf(path, sizeof(path), "%s/%s.ctx", trace_dir, tex_key[id]);
        f = fopen(path, "rb");
        tex_bytes[id] = 0;
        if (f) {
            fseek(f, 0, SEEK_END);
            tex_bytes[id] = ftell(f);
            fclose(f);
        }
    }
    return tex_bytes[id] < 0 ? 0 : tex_bytes[id];
}

static void trace_item(const u360_item* it, const u360_view* v) {
    int id = it->texture, on;
    if (id < 0 || id >= TRACE_IDS) return;
    on = !(it->x1 < v->x || it->x0 > v->x + v->w || it->y1 < v->y || it->y0 > v->y + v->h);
    if (on) tex_on_frame[id] = frame_no;
    tex_any_frame[id] = frame_no;
    if (!tex_seen[id]) {
        tex_seen[id] = 1;
        printf("TEX first drawn frame %ld: %s, %ld KB%s\n", frame_no, tex_key[id] ? tex_key[id] : "(runtime)", tex_cost(id) >> 10,
               on ? "" : " (off its view)");
    }
}

static void trace_frame(void) {
    long total = 0, off = 0;
    int id, n = 0, n_off = 0;
    for (id = 0; id < TRACE_IDS; id++) {
        if (tex_any_frame[id] != frame_no || !tex_seen[id]) continue;
        n++;
        total += tex_cost(id);
        if (tex_on_frame[id] != frame_no) {
            n_off++;
            off += tex_cost(id);
        }
    }
    if (trace_last_total < 0 || total > trace_last_total + (1 << 20) || total + (1 << 20) < trace_last_total) {
        printf("TEXSET frame %ld: %d textures, %ld MB; drawn only off view: %d, %ld MB\n", frame_no, n, total >> 20, n_off, off >> 20);
        trace_last_total = total;
    }
}

/* A check of the console's audio carry-on (u360_mix_extend: its audio thread mixing the last mix's voices on
 * while the game is late): U360_TEST_CARRY="N,F": every Nth frame, F frames carried on before it, as if
 * that frame had come F frames late. The WAV should run on without a seam (CARRY lines: where). */
static void test_carry(void) {
    static int every = -1, frames = 0;
    if (every < 0) {
        const char* e = getenv("U360_TEST_CARRY");
        every = 0;
        if (e != NULL && sscanf(e, "%d,%d", &every, &frames) != 2) every = 0;
    }
    if (every > 0 && frame_no > 0 && frame_no % every == 0) {
        unsigned long at = audio_frames;
        int done = 0, n;
        while (done < frames && (n = u360_mix_extend(frames - done < 256 ? frames - done : 256)) > 0) done += n;
        printf("CARRY frame %ld: %d frames carried on at output frame %lu\n", frame_no, done, at);
    }
}

/* U360_STACK_REPORT=1 (Windows): the guest thread's deepest stack use. Its stack is painted below the first
 * frame's depth, and the untouched paint is found again every 300 frames. The console's game thread has 16 MB
 * (u360_start(16)); this check runs with U360_STACK_MB (default 64). */
#ifdef _WIN32
__declspec(dllimport) void __stdcall GetCurrentThreadStackLimits(unsigned long long* low, unsigned long long* high);
static unsigned long long stack_lo, stack_hi, stack_peak_kb;
static int stack_on = -1;
/* On the guest's thread before the player starts (u360_guest_start_hook): the boot's depth counts too. */
static void stack_paint(void) {
    volatile char here = 0;
    if (stack_on >= 0) return;
    stack_on = getenv("U360_STACK_REPORT") != NULL;
    if (stack_on) {
        GetCurrentThreadStackLimits(&stack_lo, &stack_hi);
        stack_lo += 64 * 1024;   /* past the guard pages */
        memset((void*)(uintptr_t)stack_lo, 0xCD, (size_t)((uintptr_t)&here - 16384 - stack_lo));
    }
}
static void stack_report(void) {
    volatile char here = 0;
    stack_paint();
    if (!stack_on || frame_no % 300 != 0) return;
    {
        const unsigned* p = (const unsigned*)(uintptr_t)stack_lo;
        unsigned long long kb;
        while ((uintptr_t)p < (uintptr_t)&here && *p == 0xCDCDCDCDu) ++p;
        kb = (stack_hi - (uintptr_t)p) >> 10;
        if (kb > stack_peak_kb) stack_peak_kb = kb;
        printf("[host] frame %ld: guest stack deepest %llu KB of %llu KB\n", frame_no, stack_peak_kb, (stack_hi - stack_lo + 65536) >> 10);
    }
}
/* U360_IO_REPORT=1 (Windows): the process's file reads, a line whenever a frame read 4 MB or more (a load):
 * the console's heartbeat counts the same bytes, so a frozen console's log shows how far its load had got. */
typedef struct { unsigned long long r_ops, w_ops, o_ops, r_bytes, w_bytes, o_bytes; } host_io_counters;
__declspec(dllimport) int __stdcall GetProcessIoCounters(void* process, host_io_counters* out);
__declspec(dllimport) void* __stdcall GetCurrentProcess(void);
static void io_report(void) {
    static int on = -1;
    static unsigned long long last_bytes, last_ops;
    host_io_counters c;
    if (on < 0) on = getenv("U360_IO_REPORT") != NULL;
    if (!on || !GetProcessIoCounters(GetCurrentProcess(), &c)) return;
    if (c.r_bytes - last_bytes >= (4u << 20))
        printf("[host] frame %ld: %llu MB read since the last frame (%llu reads); %llu MB in all\n", frame_no,
               (c.r_bytes - last_bytes) >> 20, c.r_ops - last_ops, c.r_bytes >> 20);
    last_bytes = c.r_bytes;
    last_ops = c.r_ops;
}
/* The runtime's file calls, counted as the console's heartbeat counts them (main.cpp's __wrap_srt_plat_*):
 * build_console.py compiles srt_plat_win32.c with its three renamed *_real. U360_IO_COUNTS=1: the counts at each
 * frame that read 4 MB or more, and every 100th read during it; U360_IO_PARK=N: read N parks its thread (prints
 * "[io] parked", then spins), so tools/sample_native.py --after "\[io\] parked" shows what asked for it. */
#include "srt_plat.h"
int srt_plat_open_real(const char* path, int flags, srt_file** out);
int srt_plat_read_real(srt_file* f, void* buf, size_t len, size_t* done);
int srt_plat_seek_real(srt_file* f, srt_i64 offset, int whence, srt_u64* newpos);
__declspec(dllimport) void __stdcall Sleep(unsigned long ms);
static volatile long io_opens, io_reads, io_seeks;
static volatile unsigned long long io_bytes;
static long io_park = -2;
/* U360_IO_TRACE=<file>: every read of the object packs (OBJECTS<n>.PAK): "frame pack offset bytes" a line, in the
 * order asked. tools/make_readahead.py lays the packs' pages out in that order for the console (console/xsdk/main.cpp). */
static FILE* io_trace;
static int io_traced = -1;
#define IO_PACKS 8
static struct { srt_file* f; int pack; unsigned long long at; } io_pack[IO_PACKS];
static int io_pack_slot(srt_file* f) {
    int i;
    for (i = 0; i < IO_PACKS; i++) if (io_pack[i].f == f) return i;
    return -1;
}
static int io_counts = -1;
static char io_last_path[300] = "", io_pack_path[300] = "";   /* the last file opened; the first object pack */
static long io_open_now, io_open_most;   /* files open at once (xsdk has 32 slots in all) */
int srt_plat_close_real(srt_file* f);
int srt_plat_open(const char* path, int flags, srt_file** out) {
    int r;
    ++io_opens;
    snprintf(io_last_path, sizeof(io_last_path), "%s", path);
    r = srt_plat_open_real(path, flags, out);
    if (io_traced < 0) { io_traced = getenv("U360_IO_TRACE") != NULL; if (io_traced) io_trace = fopen(getenv("U360_IO_TRACE"), "w"); }
    if (r == 0) {
        const char* o = strstr(path, "OBJECTS");
        int i = o && strstr(o, ".PAK") ? io_pack_slot(NULL) : -1;
        if (i >= 0 && io_pack_path[0] == 0) snprintf(io_pack_path, sizeof(io_pack_path), "%s", path);
        if (i >= 0) { io_pack[i].f = *out; io_pack[i].pack = o[7] - '0'; io_pack[i].at = 0; }
    }
    if (r == 0 && ++io_open_now > io_open_most) io_open_most = io_open_now;
    if (io_counts < 0) io_counts = getenv("U360_IO_COUNTS") != NULL;
    if (io_counts)
        printf("[io] open #%ld %s (frame %ld, read %ld): %s; %ld open now, %ld at most\n", io_opens, path, frame_no, io_reads,
               r == 0 ? "ok" : "failed", io_open_now, io_open_most);
    return r;
}
int srt_plat_close(srt_file* f) {
    int i = f ? io_pack_slot(f) : -1;
    if (i >= 0) io_pack[i].f = NULL;
    --io_open_now;
    return srt_plat_close_real(f);
}
int srt_plat_seek(srt_file* f, srt_i64 offset, int whence, srt_u64* newpos) {
    int r = srt_plat_seek_real(f, offset, whence, newpos), i;
    ++io_seeks;
    if (r == 0 && (i = io_pack_slot(f)) >= 0) io_pack[i].at = *newpos;
    return r;
}
/* U360_READS=1: the object packs' reads from READS.PAK as on the console (u360_readahead.c), its groups read here when
 * a read waits for them; each byte held to the pack's own. */
#include "u360_readahead.h"
static int reads_on = -1;
static srt_file* reads_file;
static int reads_raw(void* ctx, unsigned off, void* dst, unsigned n) {
    srt_u64 at;
    size_t got = 0;
    if (srt_plat_seek_real((srt_file*)ctx, (srt_i64)off, SRT_SEEK_SET, &at) != 0) return -1;
    return srt_plat_read_real((srt_file*)ctx, dst, n, &got) == 0 && got == n ? 0 : -1;
}
static void reads_open(srt_file* pack) {
    char path[600];
    unsigned sizes[4] = { 0, 0, 0, 0 };
    srt_u64 at;
    size_t n = strlen(io_pack_path);
    int k;
    reads_on = 0;
    if (!getenv("U360_READS") || n < 12 || n + 12 > sizeof(path)) return;
    if (srt_plat_seek_real(pack, 0, SRT_SEEK_END, &at) != 0) return;
    sizes[0] = (unsigned)at;
    srt_plat_seek_real(pack, 0, SRT_SEEK_SET, &at);
    snprintf(path, sizeof(path), "%.*s../READS.PAK", (int)(n - 12), io_pack_path);
    if (srt_plat_open_real(path, SRT_OPEN_READ, &reads_file) != 0) { printf("[host] no %s\n", path); return; }
    k = u360_ra_open(reads_raw, reads_file, sizes);
    printf("[host] READS.PAK: %s (%d)\n", k == 0 ? "in use" : "refused", k);
    reads_on = k == 0;
}
void u360_reads_report(void) {
    if (reads_on != 1) return;
    printf("[host] frame %ld: reads ahead: %u taken (%.1f MB), %u from the pack (%.1f MB), %u groups (%.1f MB), %u jumps, %u waits%s\n", frame_no,
           u360_ra.hits, u360_ra.hit_bytes / 1048576, u360_ra.misses, u360_ra.miss_bytes / 1048576, u360_ra.groups,
           u360_ra.read_bytes / 1048576, u360_ra.jumps, u360_ra.waits, u360_ra.failed ? ", FAILED" : "");
}
static void reads_check(srt_file* f, const unsigned char* got, size_t len) {
    static unsigned char* own;
    static size_t cap;
    int slot = reads_on != 0 ? io_pack_slot(f) : -1, k, g;
    size_t at = 0;
    if (slot < 0) return;
    if (reads_on < 0) reads_open(f);
    if (reads_on != 1) return;
    if (cap < len) { own = (unsigned char*)realloc(own, len); cap = len; }
    while (at < len) {
        unsigned n = len - at > RA_PIECE ? RA_PIECE : (unsigned)(len - at);
        while ((k = u360_ra_read(io_pack[slot].pack, io_pack[slot].at + at, own + at, n)) == RA_WAIT) {
            g = u360_ra_next();
            if (g < 0) { printf("[host] READS.PAK: a wait with nothing to read\n"); exit(4); }
            u360_ra.waits++;
            u360_ra_begin(g);
            u360_ra_end(g, u360_ra_load(g) == 0);
        }
        if (k == RA_MISS) break;
        if (memcmp(own + at, got + at, n) != 0) { printf("[host] READS.PAK: wrong bytes for pack %d at %llu\n", io_pack[slot].pack, io_pack[slot].at + at); exit(4); }
        at += n;
    }
}
int srt_plat_read(srt_file* f, void* buf, size_t len, size_t* done) {
    long n = ++io_reads;
    int r = srt_plat_read_real(f, buf, len, done);
    if (r == 0 && *done > 0) reads_check(f, (const unsigned char*)buf, *done);
    io_bytes += *done;
    {
        int i = io_pack_slot(f);
        if (i >= 0 && f) {
            if (io_trace) fprintf(io_trace, "%ld %d %llu %u\n", frame_no, io_pack[i].pack, io_pack[i].at, (unsigned)*done);
            io_pack[i].at += *done;
        }
    }
    if (io_park == -2) io_park = getenv("U360_IO_PARK") ? atol(getenv("U360_IO_PARK")) : -1;
    if (io_counts < 0) io_counts = getenv("U360_IO_COUNTS") != NULL;
    if (io_counts && n % 100 == 0)
        printf("[io] frame %ld: %ld opens, %ld reads, %llu MB, %ld seeks\n", frame_no, io_opens, n, io_bytes >> 20, io_seeks);
    if (n == io_park) {
        printf("[io] parked at read %ld (frame %ld): %ld opens, %llu MB, %ld seeks; last open %s\n", n, frame_no, io_opens,
               io_bytes >> 20, io_seeks, io_last_path);
        fflush(stdout);
        for (;;) ++io_bytes;   /* spinning: the sampler takes the busiest thread */
    }
    return r;
}
#else
static void stack_report(void) {}
static void io_report(void) {}
void u360_reads_report(void) {}
#endif

static void held_peak_check(void);
static unsigned held_peak_kb, held_peak_step;
int u360_plat_frame_begin(void) {
    test_carry();
    stack_report();
    io_report();
    held_peak_check();
    if (frame_ms > 0) {
        while ((clock() - frame_start) * 1000 / CLOCKS_PER_SEC < frame_ms) {
        }
        frame_start = clock();
    }
    if (frame_no > 0 && frame_no % 300 == 0) u360_reads_report();
    if (frame_no > 0 && frame_no % 300 == 0) {
        unsigned reserved, fails, out;
        static unsigned least = 0xFFFFFFFFu;
        unsigned held;
        held_peak_check();
        out = u360_gc_memory(&reserved, &fails);
        held = u360_memory_kb() - out;
        if (held < least) least = held;
        {
            unsigned fc, fi, ff, fd = u360_fold_counts(&fc, &fi, &ff);
            printf("[host] frame %ld: effects over nothing: %u views left out, %u passes made clears, %u sprites left out, in %u frames\n",
                   frame_no, fd, fc, fi, ff);
        }
#ifdef U360_LHS_SIM
        {
            static unsigned long long last[4];
            printf("[host] frame %ld: library calls a frame (the console's): float rounding %.1f, double rounding %.1f, 64-bit divides %.1f, 32-bit divides %.1f\n",
                   frame_no, (u360_libm_calls[0] - last[0]) / 300.0, (u360_libm_calls[1] - last[1]) / 300.0,
                   (u360_libm_calls[2] - last[2]) / 300.0, (u360_libm_calls[3] - last[3]) / 300.0);
            memcpy(last, u360_libm_calls, sizeof(last));
        }
#endif
        printf("[host] frame %ld: collector's blocks %u MB, %u MB of linear memory given back: %u of %u MB held (least %u, most %u); "
               "%lu decommits, %lu commits, %u failed; %u blocks grown bare\n", frame_no, reserved >> 10, out >> 10, held >> 10,
               u360_memory_kb() >> 10, least >> 10, held_peak_kb >> 10, gc_decommits, gc_commits, fails, u360_gc_grown_blocks);
        {
            unsigned bare, kept, committed;
            u360_gc_owners(&bare, &kept, &committed);
            printf("[host] frame %ld: linear memory %u MB = collector's blocks grown %u MB (%u MB kept for reuse; %u MB of its "
                   "blocks committed) + module data and malloc %u MB (all held)\n", frame_no, u360_memory_kb() >> 10, bare >> 10,
                   kept >> 10, committed >> 10, (u360_memory_kb() - bare) >> 10);
        }
    }
    if (frame_no > 0 && frame_no % 600 == 0) {
        double secs = (double)(clock() - started) / CLOCKS_PER_SEC;
        unsigned am[7];
        u360_audio_memory(am);
        printf("[host] frame %ld: %.1f fps; last frame %lu views, %lu items, %lu vertices, %lu 3D vertices, %lu GPU mesh draws; textures %lu files, %lu runtime; "
               "audio %.1f s; memory %u MB; bad lists %lu; items off the sprite pages %u; loading-screen frames %lu; "
               "audio memory: %u clips decoded %u KB (peak %u), compressed %u KB open + %u KB kept, stream buffers %u KB, %u decoders\n",
               frame_no, frame_no / (secs > 0 ? secs : 1), views_seen, draw_items, draw_vertices, draw_vertices3d, draw_meshes3d, textures_files,
               textures_pixels, audio_frames / 48000.0, u360_memory_kb() / 1024, bad_lists, u360_remap_misses(), loading_frames,
               am[0], am[1], am[2], am[3], am[4], am[5], am[6]);
        fflush(stdout);
    }
    frame_no++;
#ifdef U360_COVERAGE
    u360_cov_frame = (unsigned)frame_no;
    if (frame_no % 600 == 0 || frames_left <= 1) cov_write();
#endif
    return frames_left-- > 0;
}

void u360_plat_host_stats(unsigned* out, int n) {
    /* no GPU here: the frame count only */
    static long frames_seen = 0;
    int i;
    for (i = 0; i < n; i++) out[i] = 0;
    if (n > 0) out[0] = (unsigned)(frame_no - frames_seen);
    frames_seen = frame_no;
}

void u360_check3d_report(void);   /* u360_draw3d.inc */

int u360_plat_pad(int index, u360_pad* out) {
    (void)out;
    return index == 0; /* one connected pad, idle (the bot drives input when given) */
}

/* U360_DUMP_DRAW=<file>:<n>: every n-th frame's draw list, as u32 frame, u32 length and the bytes:
 * u32 views, items, vertices, then the u360_view, u360_item and u360_vertex records as they are
 * (tools comparing two ways of writing it, such as ConsoleHost's U360_DRAW=managed). */
static FILE* dump_file;
static FILE* dump_keys;   /* <file>.keys: "id key" for each texture as the platform got it */
static long dump_every, dump_from, dump_to = 0x7fffffff;   /* (U360_DUMP_FROM, U360_DUMP_TO: the frames between) */
static FILE* dump_px;     /* <file>.px: the runtime textures' pixels (fonts, videos) the dumped frames draw, as last given:
                           * "frame id width height" u32 each, then RGBA */
static struct { unsigned char* px; int w, h, fresh; } dump_tex[TRACE_IDS];

void u360_plat_render_wait(void) {}
void u360_expand_mesh(const u360_frame* f, const u360_item* it, u360_vertex3d* out);
void u360_expand_scene(const u360_frame* f, const u360_item* it, float* out);

/* The frame written to the dump file (tools/draw_dump.py). */
static void dump_frame(const u360_frame* f) {
    unsigned v, i, vs = 0;
    unsigned head[8];   /* tools/draw_dump.py reads it */
    head[0] = (unsigned)frame_no;
    head[1] = 20 + f->view_count * (unsigned)sizeof(u360_view) + f->item_count * (unsigned)sizeof(u360_item) +
              f->vertex_count * (unsigned)sizeof(u360_vertex) + f->fx_count * (unsigned)sizeof(u360_fx) +
              f->vertex3d_count * (unsigned)sizeof(u360_vertex3d);
    head[2] = f->view_count;
    head[3] = f->item_count;
    head[4] = f->vertex_count;
    head[5] = f->fx_count;
    head[6] = f->vertex3d_count;
    /* the GPU's meshes after the CPU's vertices, their items pointing there (mesh and block kept to tell them) */
    for (i = 0; i < f->item_count; i++) if (f->items[i].mesh) head[6] += f->items[i].count;
    for (i = 0; i < f->item_count; i++) if (f->items[i].mesh && f->items[i].mode >= 56) vs += f->items[i].count;
    head[7] = vs;   /* then the scene program's varyings, 40 floats a vertex, its items' blocks pointing there */
    head[1] += (head[6] - f->vertex3d_count) * (unsigned)sizeof(u360_vertex3d);
    head[1] += vs * 160 + 4;
    fwrite(head, 4, 8, dump_file);
    fwrite(f->views, sizeof(u360_view), f->view_count, dump_file);
    for (i = 0, v = f->vertex3d_count, vs = 0; i < f->item_count; i++) {
        u360_item it = f->items[i];
        if (it.mesh) { it.first = v; v += it.count; }
        if (it.mesh && it.mode >= 56) { it.block = vs; vs += it.count; }
        fwrite(&it, sizeof(it), 1, dump_file);
    }
    fwrite(f->vertices, sizeof(u360_vertex), f->vertex_count, dump_file);
    fwrite(f->fx, sizeof(u360_fx), f->fx_count, dump_file);
    fwrite(f->vertices3d, sizeof(u360_vertex3d), f->vertex3d_count, dump_file);
    for (i = 0; i < f->item_count; i++)
        if (f->items[i].mesh) {
            u360_vertex3d* o = (u360_vertex3d*)malloc(f->items[i].count * sizeof(u360_vertex3d));
            if (!o) exit(3);
            u360_expand_mesh(f, &f->items[i], o);
            fwrite(o, sizeof(*o), f->items[i].count, dump_file);
            free(o);
        }
    for (i = 0; i < f->item_count; i++)
        if (f->items[i].mesh && f->items[i].mode >= 56) {
            float* o = (float*)malloc((size_t)f->items[i].count * 160);
            if (!o) exit(3);
            u360_expand_scene(f, &f->items[i], o);
            fwrite(o, 160, f->items[i].count, dump_file);
            free(o);
        }
    for (i = 0; i < f->item_count + 3 * f->fx_count; i++) {   /* the items' textures and their effects' (the paper's tile) */
        int id = i < f->item_count ? f->items[i].texture : f->fx[(i - f->item_count) / 3].textures[(i - f->item_count) % 3];
        if (id >= 0 && id < TRACE_IDS && dump_px && dump_tex[id].fresh) {
            unsigned ph[4];
            ph[0] = (unsigned)frame_no; ph[1] = (unsigned)id; ph[2] = (unsigned)dump_tex[id].w; ph[3] = (unsigned)dump_tex[id].h;
            fwrite(ph, 4, 4, dump_px);
            fwrite(dump_tex[id].px, 4, (size_t)dump_tex[id].w * dump_tex[id].h, dump_px);
            dump_tex[id].fresh = 0;
        }
    }
}

/* The console keeps the loading screen moving on a thread of its own (u360_shot.h): here each kept one is checked against
 * the next, turned to the same moment by the clock. A shot's ring must lie where the game's own next frame has them.
 * U360_DUMP_SHOTS=1: the dumped frames of a loading screen are the shots, half a second on. */
static u360_shot shot_now, shot_last;
static unsigned long shot_frames, shot_kept, shot_alone, shot_checked;
static float shot_off, shot_scroll;
static double host_ms(void) {
    struct timespec ts;
    timespec_get(&ts, TIME_UTC);
    return ts.tv_sec * 1000.0 + ts.tv_nsec / 1e6;
}
/* U360_BOOT_SHOT=<file>: the console's boot picture (u360_shot.h): of the loading screens that go by, the one with its
 * ring nearest half full; its black image and the icon alone. */
static void boot_shot(const u360_shot* s) {
    static const char* path;
    static float best = 0.2f;
    static u360_shot o;
    char keys[U360_HOST_TEXTURES][U360_SHOT_KEY];
    unsigned k, i, head[7];
    int ids[U360_HOST_TEXTURES], n = 0;
    float full = 0.0f, cx = 0.0f, cy = 0.0f, reach = 0.0f;
    unsigned at_item[U360_SHOT_ITEMS];
    FILE* q;
    if (!path) { path = getenv("U360_BOOT_SHOT"); if (!path) path = ""; }
    if (!*path) return;
    for (k = 0; k < s->spin_count; k++) {
        const u360_item* it = &s->items[s->spins[k].item];
        float area = 0.0f, r = 0.0f;
        if (it->mode != 7 || s->spins[k].rate == 0.0f) continue;   /* the ring: the mask the glow shows through */
        for (i = it->first; i + 2 < it->first + it->count; i += 3) {
            const u360_vertex* v = s->vertices + i;
            area += fabsf((v[1].x - v[0].x) * (v[2].y - v[0].y) - (v[2].x - v[0].x) * (v[1].y - v[0].y)) * 0.5f;
        }
        for (i = it->first; i < it->first + it->count; i++) {
            float dx = s->vertices[i].x - s->spins[k].x, dy = s->vertices[i].y - s->spins[k].y, d = sqrtf(dx * dx + dy * dy);
            if (d > r) r = d;
        }
        if (r > 0.0f) full = area / (2.0f * r * r);   /* a full one: a square of that half diagonal */
        cx = s->spins[k].x; cy = s->spins[k].y; reach = r;
        break;
    }
    if (fabsf(full - 0.5f) >= best) return;
    o = *s;
    o.item_count = o.vertex_count = o.fx_count = o.spin_count = 0;
    for (k = 0; k < s->item_count; k++) {
        const u360_item* it = &s->items[k];
        int near = 1;
        at_item[k] = ~0u;
        for (i = it->first; i < it->first + it->count; i++)
            if (fabsf(s->vertices[i].x - cx) > 1.5f * reach || fabsf(s->vertices[i].y - cy) > 1.5f * reach) near = 0;
        if (k != 0 && !near) continue;   /* 0: the black image */
        at_item[k] = o.item_count;
        o.items[o.item_count] = *it;
        o.items[o.item_count].first = o.vertex_count;
        memcpy(o.vertices + o.vertex_count, s->vertices + it->first, it->count * sizeof(u360_vertex));
        o.vertex_count += it->count;
        if (it->mode == 52 && it->block < s->fx_count) {
            o.items[o.item_count].block = o.fx_count;
            o.fx[o.fx_count++] = s->fx[it->block];
        }
        o.item_count++;
    }
    for (k = 0; k < s->spin_count; k++) {
        if (at_item[s->spins[k].item] == ~0u) continue;
        o.spins[o.spin_count] = s->spins[k];
        o.spins[o.spin_count++].item = at_item[s->spins[k].item];
    }
    o.view.items = o.item_count;
    memset(keys, 0, sizeof(keys));
    for (k = 0; k < o.item_count + o.fx_count; k++)
        for (i = 0; i < 3; i++) {
            int* t = k >= o.item_count ? &o.fx[k - o.item_count].textures[i] : i == 0 ? &o.items[k].texture : &o.items[k].textures[i - 1];
            int j;
            if (*t < 0) continue;
            if (*t < TRACE_IDS && dump_tex[*t].px) {   /* made at run time: only the plain white one, as no texture */
                int white = 1, b, bytes = dump_tex[*t].w * dump_tex[*t].h * 4;
                for (b = 0; b < bytes; b++) white &= dump_tex[*t].px[b] == 255;
                if (white) { *t = -1; continue; }
            }
            for (j = 0; j < n && ids[j] != *t; j++) {}
            if (j == n) {
                if (n == U360_HOST_TEXTURES || *t >= TRACE_IDS || !tex_key[*t] || strlen(tex_key[*t]) >= U360_SHOT_KEY) {
                    printf("[host] the boot's picture not made: texture %d\n", *t);
                    return;
                }
                ids[n] = *t;
                strcpy(keys[n++], tex_key[*t]);
            }
            *t = j;
        }
    q = fopen(path, "wb");
    if (!q) { printf("[host] cannot write %s\n", path); return; }
    best = fabsf(full - 0.5f);
    memcpy(head, "CSHT", 4);
    head[1] = 1; head[2] = o.item_count; head[3] = o.vertex_count; head[4] = o.fx_count; head[5] = o.spin_count; head[6] = (unsigned)n;
    fwrite(head, 4, 7, q);
    fwrite(&o.view, sizeof(o.view), 1, q);
    fwrite(o.items, sizeof(u360_item), o.item_count, q);
    fwrite(o.vertices, sizeof(u360_vertex), o.vertex_count, q);
    fwrite(o.fx, sizeof(u360_fx), o.fx_count, q);
    fwrite(o.spins, sizeof(u360_spin), o.spin_count, q);
    fwrite(keys, U360_SHOT_KEY, (size_t)n, q);
    fclose(q);
    printf("[host] the boot's picture: frame %ld, ring %.2f full, %u items, %u vertices, %d textures\n", frame_no, full, o.item_count, o.vertex_count, n);
}
/* The black spells up to the title's scene, where the console shows the boot's picture (main.cpp black_frame). */
static void black_check(const u360_frame* f) {
    static int over;
    static long from;
    static double since;
    unsigned k, meshes = 0;
    if (over) return;
    for (k = 0; k < f->item_count; k++) meshes += f->items[k].mesh != 0;
    if (u360_frame_black(f)) {
        if (!from) { from = frame_no; since = host_ms(); }
        return;
    }
    if (from && frame_no - from >= 30)
        printf("[host] black before the title: frames %ld to %ld, %.0f ms, then %u items\n", from, frame_no - 1, host_ms() - since, f->item_count);
    from = 0;
    if (meshes || f->loading) over = 1;
}
static void shot_check(const u360_frame* f) {
    static int dump_shots = -1;
    double t = host_ms();
    int took;
    unsigned k, n;
    if (dump_shots < 0) dump_shots = getenv("U360_DUMP_SHOTS") != NULL;
    black_check(f);
    if (!f->loading) {
        if (shot_frames)
            printf("[host] loading screen to frame %ld: %lu frames, %lu kept (%lu with nothing else drawn), %u items, %u vertices, %u moving; "
                   "%lu compared with the frame before moved on by the clock, at most %.2f px and %.4f of a noise's width apart\n",
                   frame_no, shot_frames, shot_kept, shot_alone, shot_last.item_count, shot_last.vertex_count, shot_last.spin_count, shot_checked, shot_off, shot_scroll);
        shot_frames = shot_kept = shot_alone = shot_checked = 0;
        shot_off = shot_scroll = 0.0f;
        return;
    }
    shot_frames++;
    if (!(took = u360_shot_take(&shot_now, f, t))) return;
    if (took == 2) shot_alone++;
    if (shot_kept++) {
        u360_frame a, c;
        u360_shot_frame(&shot_last, t, &a);
        u360_shot_frame(&shot_now, t, &c);
        for (n = 0; n < shot_last.spin_count && n < shot_now.spin_count; n++) {
            const u360_item *x = &a.items[shot_last.spins[n].item], *y = &c.items[shot_now.spins[n].item];
            if (x->count != y->count || x->texture != y->texture) continue;
            for (k = 0; k < x->count; k++)   /* the same mesh: a ring filled further is another */
                if (a.vertices[x->first + k].u != c.vertices[y->first + k].u || a.vertices[x->first + k].v != c.vertices[y->first + k].v) break;
            if (k < x->count) continue;
            shot_checked++;
            if (x->mode == 52 && y->mode == 52)
                for (k = 6; k < 12; k++) {
                    float d = fabsf(a.fx[x->block].v[k] - c.fx[y->block].v[k]);
                    if (d > 0.5f) d = 1.0f - d;
                    if (d > shot_scroll) shot_scroll = d;
                }
            for (k = 0; k < x->count; k++) {
                float dx = a.vertices[x->first + k].x - c.vertices[y->first + k].x, dy = a.vertices[x->first + k].y - c.vertices[y->first + k].y;
                float d = sqrtf(dx * dx + dy * dy);
                if (d > shot_off) shot_off = d;
            }
        }
    }
    shot_last = shot_now;
    boot_shot(&shot_now);
    if (dump_shots && dump_file && dump_every > 0 && frame_no % dump_every == 0) {
        u360_frame a;
        u360_shot_frame(&shot_now, t + 500.0, &a);
        dump_frame(&a);
    }
}

void u360_plat_draw(const u360_frame* f) {
    unsigned v, i;
    shot_check(f);
    if (f->loading) ++loading_frames;
    if (drawn_trace) {
        fprintf(drawn_trace, "F %ld %d", frame_no, f->loading ? 1 : 0);
        for (i = 0; i < f->item_count; i++) {
            int id = f->items[i].texture;
            if (id >= 0 && id < TRACE_IDS && !f->loading) drawn_density(f, &f->items[i]);
            if (id < 0 || id >= TRACE_IDS || drawn_mark[id] == frame_no + 1) continue;
            drawn_mark[id] = frame_no + 1;
            fprintf(drawn_trace, " %d", id);
        }
        fputc('\n', drawn_trace);
    }
    views_seen = f->view_count;
    draw_items = draw_vertices = draw_vertices3d = draw_meshes3d = 0;
    /* U360_TRACE_3D=<frame>[,<frame>...]: that frame's CPU-path 3D items (their first vertex in clip space), by view */
    {
        static const char* t3 = (const char*)-1;
        if (t3 == (const char*)-1) t3 = getenv("U360_TRACE_3D");
        if (t3) {
            char key[24];
            const char* hit;
            snprintf(key, sizeof key, "%ld", frame_no);
            hit = strstr(t3, key);
            if (hit && (hit == t3 || hit[-1] == ',') && (hit[strlen(key)] == 0 || hit[strlen(key)] == ','))
                for (v = 0; v < f->view_count; v++)
                    for (i = f->views[v].first_item; i < f->views[v].first_item + f->views[v].items && i < f->item_count; i++) {
                        const u360_item* it = &f->items[i];
                        if (it->mode < 40 || it->mode > 72 || it->mode == 66 || it->mode == 68 || it->mode == 69 || it->mode == 51 || it->mode == 52 || it->mode == 60 || it->mesh) continue;
                        if (it->first + it->count > f->vertex3d_count || it->count == 0) continue;
                        {
                            const u360_vertex3d* q = &f->vertices3d[it->first];
                            fprintf(stderr, "TRACE3D frame %ld view %u target %u item %u mode %u count %u tex %d v0 (%.3f %.3f %.3f %.3f) col %u %u %u %u\n",
                                    frame_no, v, f->views[v].target, i, it->mode, it->count, it->texture, q->x / q->w, q->y / q->w, q->z / q->w, q->w,
                                    q->color[0], q->color[1], q->color[2], q->color[3]);
                        }
                    }
        }
    }
    if (dump_file && dump_every > 0 && frame_no % dump_every == 0 && (long)frame_no >= dump_from && (long)frame_no <= dump_to) dump_frame(f);
    {
        unsigned drawn[64], nd = 0, cur = 0, k;
        int open = 0;
        for (v = 0; v < f->view_count; v++) {
            const u360_view* view = &f->views[v];
            int again = 0, whole;
            if (open && view->target == cur) continue;
            open = 1;
            cur = view->target;
            if (view->target == 0) continue;
            for (k = 0; k < nd; k++) again |= drawn[k] == view->target;
            if (!again && nd < 64) drawn[nd++] = view->target;
            whole = view->x <= 0 && view->y <= 0 && view->x + view->w >= (float)view->tw && view->y + view->h >= (float)view->th;
            if (again && !(view->clear & 4u) && !((view->clear & 1u) && whole)) rt_resumes++;
        }
    }
    for (v = 0; v < f->view_count; v++) {
        const u360_view* view = &f->views[v];
        if (view->first_item + view->items > f->item_count) { bad_lists++; return; }
        for (i = view->first_item; i < view->first_item + view->items; i++) {
            const u360_item* it = &f->items[i];
            if (((it->mode >= 40 && it->mode <= 48) || it->mode == 50 || (it->mode >= 56 && it->mode <= 62 && it->mode != 60) || it->mode == 67) && it->mesh) {   /* a GPU mesh draw: its index range and blocks */
                const u360_mesh3d* m = u360_mesh3d_at(it->mesh - 1);
                if (!m || it->count % 3 != 0 || it->first + it->count > m->ni || it->block >= f->block3d_count || it->env >= f->env3d_count) {
                    bad_lists++;
                    return;
                }
                draw_items++;
                draw_meshes3d++;
                continue;
            }
            if (((it->mode >= 52 && it->mode <= 54) || it->mode == 66 || it->mode == 68 || it->mode == 69) && it->block >= f->fx_count) { bad_lists++; return; }
            if ((it->mode >= 40 && it->mode <= 48) || it->mode == 50 || (it->mode >= 53 && it->mode <= 55) || (it->mode >= 63 && it->mode <= 65) || (it->mode >= 70 && it->mode <= 72) || it->mode == 74 || it->mode == 75) {   /* 3D items index the clip-space vertices */
                if (it->count % 3 != 0 || it->first + it->count > f->vertex3d_count) { bad_lists++; return; }
                draw_items++;
                draw_vertices3d += it->count;
                continue;
            }
            if (it->count % 3 != 0 || it->first + it->count > f->vertex_count) { bad_lists++; return; }
            if (trace_dir) trace_item(it, view);
            draw_items++;
            draw_vertices += it->count;
        }
    }
    if (trace_dir) trace_frame();
}

/* U360_TRACE_PREFETCH=1: each read-ahead asked for, with the frame (the console's loader reads them). */
static int trace_prefetch = -1;
void u360_plat_texture_prefetch(int id, int wanted) {
    if (trace_prefetch < 0) trace_prefetch = getenv("U360_TRACE_PREFETCH") != NULL;
    if (trace_prefetch && id >= 0 && id < TRACE_IDS)
        printf("PREFETCH frame %ld%s: %s\n", frame_no, wanted ? " wanted" : "", tex_key[id] ? tex_key[id] : "(runtime)");
    if (drawn_trace) fprintf(drawn_trace, "A %ld %d %d\n", frame_no, id, wanted);
}

/* A level's page kept as stored bytes on the console (its fill under the hourglass): traced ("G frame id"). */
/* The collector's pages: decommitted and committed in the linear memory's reservation (VirtualAlloc'd by
 * srt_plat_win32.c), so a touch of a page given back faults here as it would freeze the console. */
/* The most linear memory held so far (grown, less the collector's pages given back): the console's physical cost.
 * U360_MEM_STEPS=1 prints each new peak in 4 MB steps, in order with the player's own output (which phase it was). */
static int mem_steps = -1;
static void held_peak_check(void) {
    unsigned out = u360_gc_memory(NULL, NULL), total = u360_memory_kb(), held = total - out;
    if (held <= held_peak_kb) return;
    held_peak_kb = held;
    if (mem_steps < 0) mem_steps = getenv("U360_MEM_STEPS") != NULL && atoi(getenv("U360_MEM_STEPS")) != 0;
    if (mem_steps && held >> 12 > held_peak_step) {
        held_peak_step = held >> 12;
        u360_drain_output();   /* the player's own lines so far first: which phase it was */
        printf("[mem] frame %ld: held %u MB (new peak), linear memory %u MB, %u MB given back\n", frame_no, held >> 10,
               total >> 10, out >> 10);
    }
}
#ifdef _WIN32
__declspec(dllimport) void* __stdcall VirtualAlloc(void* p, size_t n, unsigned long type, unsigned long protect);
__declspec(dllimport) int __stdcall VirtualFree(void* p, size_t n, unsigned long type);
int u360_plat_memory_decommit(void* p, size_t n) {
    ++gc_decommits;
    return VirtualFree(p, n, 0x4000 /* MEM_DECOMMIT */) ? 0 : -1;
}
int u360_plat_memory_commit(void* p, size_t n) {
    int r;
    ++gc_commits;
    r = VirtualAlloc(p, n, 0x1000 /* MEM_COMMIT */, 0x04 /* PAGE_READWRITE */) != NULL ? 0 : -1;
    held_peak_check();
    return r;
}
#else
int u360_plat_memory_decommit(void* p, size_t n) { (void)p; (void)n; return -1; }
int u360_plat_memory_commit(void* p, size_t n) { (void)p; (void)n; return 0; }
#endif

int u360_plat_file_write(const char* path, const void* data, size_t n) {
    FILE* f = getenv("U360_FILE_WRITE_FAILS") ? NULL : fopen(path, "wb");   /* the env: the fallback, tested */
    int ok;
    if (f == NULL) {
        printf("[host] file write: cannot open %s (left to the game)\n", path);
        return 0;
    }
    ok = n == 0 || fwrite(data, 1, n, f) == n;
    fclose(f);
    printf("[host] file write: %s, %u bytes%s\n", path, (unsigned)n, ok ? "" : " (short: left to the game)");
    return ok;
}

int u360_plat_texture_tight(void) {
    static int tight = -1;   /* asked every frame: getenv once */
    if (tight < 0) tight = getenv("U360_TEXTURE_TIGHT") != NULL;
    return tight;
}

void u360_plat_texture_guess(int id) {
    if (drawn_trace) fprintf(drawn_trace, "G %ld %d\n", frame_no, id);
}

/* A scene's first seconds' page (its learned list, read under the hold on the console): traced ("A frame id 3"), and
 * counted (U360_TRACE_PREFETCH=1 names them). */
static unsigned first_asked;
void u360_plat_texture_first(int id) {
    if (id < 0) {
        if (first_asked) printf("[host] first seconds' pages asked for: %u\n", first_asked);
        first_asked = 0;
        return;
    }
    ++first_asked;
    if (trace_prefetch < 0) trace_prefetch = getenv("U360_TRACE_PREFETCH") != NULL;
    if (trace_prefetch && id < TRACE_IDS) printf("PREFETCH frame %ld first: %s\n", frame_no, tex_key[id] ? tex_key[id] : "(runtime)");
    if (drawn_trace) fprintf(drawn_trace, "A %ld %d 3\n", frame_no, id);
}

/* The locked 30's frame in between: not drawn here; U360_TWEEN=1 says yes when asked, 2 for every frame (the bot's
 * scripted runs never ask), and U360_TRACE_TWEEN=1 tells, every 300 frames, how many items moved and the largest
 * move (a PC check of the matching). */
int u360_plat_tween(int on) {
    static int allowed = -1;
    if (allowed < 0) allowed = getenv("U360_TWEEN") != NULL ? atoi(getenv("U360_TWEEN")) : 0;
    return allowed == 2 || (on && allowed == 1);
}
void u360_plat_draw_tween(const u360_frame* f, const float* shifts) {
    static int trace = -1;
    static unsigned frames, items, moved;
    static float most;
    unsigned i;
    if (trace < 0) trace = getenv("U360_TRACE_TWEEN") != NULL;
    if (!trace) return;
    frames++;
    for (i = 0; i < f->item_count; i++) {
        float dx = shifts[2 * i], dy = shifts[2 * i + 1], d = dx * dx + dy * dy;
        items++;
        if (d > 0.0f) moved++;
        if (d > most) most = d;
    }
    if (frames % 300 == 0) {
        printf("TWEEN frame %ld: %u frames, %u items, %u moved, the largest half-move %.1f px\n", frame_no, frames, items, moved,
               (double)sqrtf(most));
        items = moved = 0;
        most = 0.0f;
    }
}

/* Textures read at once here: none ever pending. */
int u360_plat_textures_pending(void) { return 0; }
void u360_plat_textures_scene(int begin) {
    if (trace_prefetch < 0) trace_prefetch = getenv("U360_TRACE_PREFETCH") != NULL;
    if (trace_prefetch) printf("PREFETCH frame %ld: scene read-ahead %s\n", frame_no, begin ? "begins" : "ends");
    if (drawn_trace) fprintf(drawn_trace, "S %ld %d\n", frame_no, begin);
}
int u360_plat_textures_waited(void) { return 0; }
/* The PC has room: U360_FREE_MB plays a console's figure (ChobFile's whole reads). U360_CONSOLE_MB=n plays the
 * console's as it changes: n MB for the player (the console's free memory when the player starts, less what the
 * textures keep), less the player's linear memory in use (the collector's pages given back left out), so the
 * engine's low-memory cuts (ChobFile.LowMemory) come as they would there. */
int u360_plat_free_mb(void) {
    static int mb = -1, console_mb = -1;
    if (mb < 0) {
        mb = getenv("U360_FREE_MB") ? atoi(getenv("U360_FREE_MB")) : 1024;
        console_mb = getenv("U360_CONSOLE_MB") ? atoi(getenv("U360_CONSOLE_MB")) : 0;
    }
    if (console_mb > 0) {
        int used = (int)((u360_memory_kb() - u360_gc_memory(NULL, NULL)) / 1024u);
        return console_mb - used > 0 ? console_mb - used : 0;
    }
    return mb;
}
/* No output playing in real time here (the WAV takes what is mixed): the player mixes each frame's time. */
int u360_plat_audio_queued(void) { return -1; }

void u360_plat_texture_file(int id, const char* key) {
    textures_files++;
    if (drawn_trace) fprintf(drawn_trace, "K %d %s\n", id, key);
    if (dump_keys) {
        fprintf(dump_keys, "%d %s\n", id, key);
        fflush(dump_keys);
    }
    if (id >= 0 && id < TRACE_IDS) {
        free(tex_key[id]);
        tex_key[id] = (char*)malloc(strlen(key) + 1);
        if (tex_key[id]) strcpy(tex_key[id], key);
        tex_bytes[id] = -1;
        tex_seen[id] = 0;
    }
}

void u360_plat_texture_pixels(int id, int width, int height, const unsigned char* bgra) {
    if ((dump_px || (getenv("U360_BOOT_SHOT") && width <= 16)) && id >= 0 && id < TRACE_IDS) {
        size_t n = (size_t)width * height * 4;
        unsigned char* p = (unsigned char*)realloc(dump_tex[id].px, n ? n : 1);
        if (p) {
            memcpy(p, bgra, n);
            dump_tex[id].px = p; dump_tex[id].w = width; dump_tex[id].h = height; dump_tex[id].fresh = 1;
        }
    }
    textures_pixels++;
    if (drawn_trace) fprintf(drawn_trace, "P %d\n", id);
    if (id >= 0 && id < TRACE_IDS) {
        free(tex_key[id]);
        tex_key[id] = NULL;
        tex_bytes[id] = (long)width * height * 4;
    }
}

void u360_plat_audio_native(const float* lr, int frames) {
    /* the WAV writer reads little-endian floats: this PC is one */
    u360_plat_audio((const unsigned char*)lr, frames);
}

void u360_plat_audio(const unsigned char* f32le, int frames) {
    audio_frames += (unsigned long)frames;
    if (wav) {
        /* 16-bit for the WAV, rounded half to even as the managed writer did (Math.Round) */
        static short pcm[48000 * 2];
        int i;
        for (i = 0; i < frames * 2; i++) {
            float f;
            unsigned u = (unsigned)f32le[4 * i] | ((unsigned)f32le[4 * i + 1] << 8) | ((unsigned)f32le[4 * i + 2] << 16) |
                         ((unsigned)f32le[4 * i + 3] << 24);
            memcpy(&f, &u, 4);
            f = f < -1.0f ? -1.0f : f > 1.0f ? 1.0f : f;
            pcm[i] = (short)lrintf(f * 32767.0f);
        }
        fwrite(pcm, 4, (size_t)frames, wav);
    }
}

void u360_plat_log(const char* text, size_t len) {
    fwrite(text, 1, len, stdout);
    fflush(stdout);
}

static void wav_header(FILE* f, unsigned long frames) {
    unsigned char h[44];
    unsigned long bytes = frames * 4;
    memcpy(h, "RIFF", 4);
    h[4] = (unsigned char)(bytes + 36); h[5] = (unsigned char)((bytes + 36) >> 8);
    h[6] = (unsigned char)((bytes + 36) >> 16); h[7] = (unsigned char)((bytes + 36) >> 24);
    memcpy(h + 8, "WAVEfmt ", 8);
    h[16] = 16; h[17] = h[18] = h[19] = 0;
    h[20] = 1; h[21] = 0; h[22] = 2; h[23] = 0;
    h[24] = 0x80; h[25] = 0xBB; h[26] = 0; h[27] = 0;          /* 48000 */
    h[28] = 0x00; h[29] = 0xEE; h[30] = 0x02; h[31] = 0;       /* 192000 */
    h[32] = 4; h[33] = 0; h[34] = 16; h[35] = 0;
    memcpy(h + 36, "data", 4);
    h[40] = (unsigned char)bytes; h[41] = (unsigned char)(bytes >> 8);
    h[42] = (unsigned char)(bytes >> 16); h[43] = (unsigned char)(bytes >> 24);
    fseek(f, 0, SEEK_SET);
    fwrite(h, 1, 44, f);
}

/* U360_STORE_CHECK: a guest store outside the linear memory (the console would have written into whatever lies past
 * it). Where it came from, as an offset into this executable (the link map names it); then out. */
#ifdef _WIN32
__declspec(dllimport) void* __stdcall GetModuleHandleA(const char* name);
#endif
void u360_plat_wild_store(unsigned address, unsigned count, unsigned memory, void* caller) {
#ifdef _WIN32
    unsigned long long at = (unsigned long long)((char*)caller - (char*)GetModuleHandleA(NULL));
#else
    unsigned long long at = (unsigned long long)(uintptr_t)caller;
#endif
    printf("WILD STORE: the guest stored %u bytes at 0x%08x, outside its %u KB linear memory, from host_native+0x%llx\n",
           count, address, memory >> 10, at);
    fflush(stdout);
    exit(86);
}

int main(int argc, char** argv) {
    static const char* defaults[] = { "cuphead360", "run", "--console", "1", "--data", "/work/GameData", "--save",
                                      "/work/managed/save_native" };
    const char* guest[64];
    int guestc = 0, i, code;
    const char* root = ".";
    const char* wav_path = NULL;
    unsigned memory_mb = 448;   /* the console's reservation (console/xsdk/CMakeLists.txt, U360_MEMORY_MB): what does not fit there stops here too */
    for (i = 1; i < argc; i++) {
        if (!strcmp(argv[i], "--root") && i + 1 < argc) root = argv[++i];
        else if (!strcmp(argv[i], "--frames") && i + 1 < argc) frames_left = atol(argv[++i]);
        else if (!strcmp(argv[i], "--memory") && i + 1 < argc) memory_mb = (unsigned)atoi(argv[++i]);
        else if (!strcmp(argv[i], "--audio-out") && i + 1 < argc) wav_path = argv[++i];
        else if (!strcmp(argv[i], "--")) { i++; break; }
        else { fprintf(stderr, "usage: %s [--root DIR] [--frames N] [--memory MB] [--audio-out F] [-- args]\n", argv[0]); return 2; }
    }
    if (i < argc) {
        guest[guestc++] = "cuphead360";
        for (; i < argc && guestc < 63; i++) guest[guestc++] = argv[i];
    } else {
        for (guestc = 0; guestc < (int)(sizeof(defaults) / sizeof(defaults[0])); guestc++) guest[guestc] = defaults[guestc];
    }
    if (wav_path) {
        wav = fopen(wav_path, "wb");
        if (wav) fwrite("\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0", 1, 44, wav);
    }
    trace_dir = getenv("U360_TRACE_TEX");
    if (getenv("U360_TRACE_DRAWN")) drawn_trace = fopen(getenv("U360_TRACE_DRAWN"), "w");
    if (getenv("U360_GC_DECOMMIT") && atoi(getenv("U360_GC_DECOMMIT")) == 0) u360_gc_memory_off = 1;
    if (getenv("U360_FOLD_EFFECTS") && atoi(getenv("U360_FOLD_EFFECTS")) == 0) u360_fold_effects = 0;
    if (getenv("U360_TRACE_COVER")) u360_cover_path = getenv("U360_TRACE_COVER");
    if (getenv("U360_TRACE_MISSES")) { extern int rm_trace_misses; rm_trace_misses = atoi(getenv("U360_TRACE_MISSES")); }
    {
        extern int u360_pcm_whole;
        u360_pcm_whole = getenv("U360_PCM_WHOLE") != NULL;
    }
    if (getenv("U360_DUMP_DRAW")) {
        static char path[1024];
        char* colon;
        strncpy(path, getenv("U360_DUMP_DRAW"), sizeof(path) - 1);
        colon = strrchr(path, ':');
        if (colon && colon > path + 1) {
            *colon = 0;
            dump_every = atol(colon + 1);
            if (getenv("U360_DUMP_FROM")) dump_from = atol(getenv("U360_DUMP_FROM"));
            if (getenv("U360_DUMP_TO")) dump_to = atol(getenv("U360_DUMP_TO"));
            dump_file = fopen(path, "wb");
            {
                static char kp[1100];
                sprintf(kp, "%s.keys", path);
                dump_keys = fopen(kp, "w");
                sprintf(kp, "%s.px", path);
                dump_px = fopen(kp, "wb");
            }
        }
    }
    frame_ms = getenv("U360_FRAME_MS") ? atol(getenv("U360_FRAME_MS")) : 0;
    /* The module's data segments: the C stage's file (work/managed/c, from the repository's root), or
     * U360_PLAYER_DATA; the console reads <root>/GameData/PLAYER.DAT (stage_console.py puts it there). */
    u360_player_data_at(getenv("U360_PLAYER_DATA") ? getenv("U360_PLAYER_DATA") : "work/managed/c/PLAYER.DAT");
    /* U360_START_WAIT_MS: wait before the game starts, for a profiler to find this process's thread in its boot */
    if (getenv("U360_START_WAIT_MS")) { printf("[host] waiting\n"); fflush(stdout); Sleep((unsigned long)atol(getenv("U360_START_WAIT_MS"))); }
    for (i = 0; i < TRACE_IDS; i++) tex_bytes[i] = -1;
    started = clock();
    /* meshes drawn from GPU copies, as the console draws them (U360_GPU3D=0: transformed here, the old path);
     * U360_CHECK3D=1 compares the two for every mesh draw */
    u360_gpu_meshes = !getenv("U360_GPU3D") || atoi(getenv("U360_GPU3D")) != 0;
    /* U360_START_DELAY_MS: wait before the guest starts, so tools/sample_native.py (triggered by this line) has its
     * symbols loaded when the boot begins (the PC's whole boot is shorter than the sampler's set-up). */
    if (getenv("U360_START_DELAY_MS")) {
        printf("[host] waiting %s ms before the guest starts\n", getenv("U360_START_DELAY_MS"));
        fflush(stdout);
#ifdef _WIN32
        Sleep((unsigned long)atol(getenv("U360_START_DELAY_MS")));
#endif
    }
#ifdef _WIN32
    {
        extern void (*u360_guest_start_hook)(void);
        u360_guest_start_hook = stack_paint;
    }
#endif
    code = u360_run(root, guestc, guest, memory_mb, getenv("U360_STACK_MB") ? (unsigned)atoi(getenv("U360_STACK_MB")) : 64, -1);
    u360_check3d_report();
    if (wav) { wav_header(wav, audio_frames); fclose(wav); }
    if (dump_file) fclose(dump_file);
    if (dump_px) fclose(dump_px);
    u360_cover_write();
    if (drawn_trace) {
        for (i = 0; i < TRACE_IDS; i++)
            if (drawn_du[i] > 0 || drawn_dv[i] > 0) fprintf(drawn_trace, "D %d %.1f %.1f\n", i, drawn_du[i], drawn_dv[i]);
        fclose(drawn_trace);
    }
    printf("[host] exit %d after %ld frames; linear memory %u MB; bad lists %lu; render texture passes going on from earlier in their frame %lu\n",
           code, frame_no, u360_memory_kb() / 1024, bad_lists, rt_resumes);
    return code;
}
