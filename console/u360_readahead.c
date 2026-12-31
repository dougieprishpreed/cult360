/* The object packs' pages read ahead of the game (GameData/READS.PAK, tools/make_readahead.py).
 *
 * A scene load asks for thousands of small pieces of OBJECTS0.PAK, all over its 1.9 GB: on the console's USB drive
 * ~6 ms a request, 35 of the 85 s Game Biome Intro took to load (run 17), the game's thread waiting for each. READS.PAK
 * holds the same pages in the order the loads ask for them, LZ4 in groups of RA_GROUP pages: a thread reads it front to
 * back into a ring of pages, and the game's reads are copied from there.
 *
 *   'CHRA' u32 version (1), groups, positions, u32[4] the size of OBJECTS<n>.PAK for n 0-3 (0 none; checked at open)
 *   groups + 1 u32: each group's place in the file
 *   positions u32: the page at each position of the stream (pack << 28 | offset / RA_PAGE)
 *   positions x (u32 page, u32 position), sorted: where a page is
 *   the groups: u32 0 (stored as it is) or the LZ4 block's size, then the bytes
 *
 * The layout is made for this ring (make_readahead.py plays the reads through one of the same size, and gives a page
 * asked for again after it left the ring a second position). A read the ring has not got is made from the pack as
 * before, so a load no recording covers, or one in another order, only loses the speed. When RA_LOST reads in a row lie
 * together somewhere else in the stream (a scene loaded again, a step the player skipped), the reader goes on there.
 *
 * The caller brings the threads and the lock (console/xsdk/main.cpp; host_native.c reads ahead on the game's thread).
 * C89, like u360_imports.c. */
#include <stdlib.h>
#include <string.h>
#include "u360_host.h"
#include "u360_readahead.h"

#define RA_BYTES (RA_GROUP * RA_PAGE)

static unsigned char* ring;
static unsigned char* stored;          /* a group's bytes as the file has them */
static unsigned* table;                /* the header's tables, host order */
static unsigned *group_at, *page_of, *sorted;
static unsigned groups, positions;
static unsigned long long pack_size[4];
static unsigned head;                  /* the next position to read: positions low..head-1 are in the ring */
static unsigned low;
static unsigned used;                  /* one past the furthest position the game took */
static unsigned lost, lost_at;         /* reads in a row that lay together elsewhere in the stream, and where */
static int active;                     /* a read has asked for a page of the stream: the reader works */
static u360_ra_file file_read;
static void* file_ctx;
u360_ra_stats u360_ra;

static unsigned rd32(const unsigned char* p) {
    return (unsigned)p[0] | ((unsigned)p[1] << 8) | ((unsigned)p[2] << 16) | ((unsigned)p[3] << 24);
}

int u360_ra_open(u360_ra_file read, void* ctx, const unsigned* sizes) {
    unsigned char h[32];
    unsigned i, n;
    if (read(ctx, 0, h, 32) != 0 || memcmp(h, "CHRA", 4) != 0 || rd32(h + 4) != 1) return -1;
    groups = rd32(h + 8);
    positions = rd32(h + 12);
    if (positions == 0 || groups != (positions + RA_GROUP - 1) / RA_GROUP || positions > 1u << 20) return -1;
    for (i = 0; i < 4; i++) {
        unsigned s = rd32(h + 16 + 4 * i);
        if (s != 0 && s != sizes[i]) return -2;   /* another build's pack */
        pack_size[i] = s;
    }
    n = groups + 1 + 3 * positions;
    table = (unsigned*)malloc(n * 4);
    stored = (unsigned char*)malloc(RA_BYTES + 4);
    ring = (unsigned char*)malloc(RA_RING * RA_PAGE);
    if (!table || !stored || !ring || read(ctx, 32, table, n * 4) != 0) {
        free(table); free(stored); free(ring);
        table = NULL; stored = NULL; ring = NULL;
        return -3;
    }
    for (i = 0; i < n; i++) table[i] = rd32((const unsigned char*)&table[i]);
    group_at = table;
    page_of = table + groups + 1;
    sorted = page_of + positions;
    for (i = 0; i < groups; i++)
        if (group_at[i + 1] <= group_at[i] || group_at[i + 1] - group_at[i] > RA_BYTES + 4) return -4;
    file_read = read;
    file_ctx = ctx;
    head = low = used = lost = lost_at = 0;
    active = 0;
    return 0;
}

int u360_ra_ready(void) { return ring != NULL && file_read != NULL; }

/* The reader's next group, or -1 when it has none to read now (the ring is far enough ahead, or nothing asked yet). */
int u360_ra_next(void) {
    if (!u360_ra_ready() || !active || head >= positions) return -1;
    if (head + RA_GROUP > used + RA_AHEAD) return -1;
    return (int)(head / RA_GROUP);
}

/* Lock held: the ring's pages the group will go over are no longer read. */
void u360_ra_begin(int group) {
    unsigned end = ((unsigned)group + 1) * RA_GROUP;
    if (end > RA_RING && low < end - RA_RING) low = end - RA_RING;
}

/* Without the lock: the group from the file into its place in the ring. 0, or -1 (the file or its bytes are bad). */
int u360_ra_load(int group) {
    unsigned at = group_at[group], n = group_at[group + 1] - at;
    unsigned char* dst = ring + ((unsigned)group * RA_GROUP % RA_RING) * RA_PAGE;
    if (n < 5 || file_read(file_ctx, at, stored, n) != 0) return -1;
    u360_ra.read_bytes += n;
    u360_ra.groups++;
    if (rd32(stored) == 0) {
        if (n - 4 != RA_BYTES) return -1;
        memcpy(dst, stored + 4, RA_BYTES);
        return 0;
    }
    return u360_lz4_decode(stored + 4, n - 4, dst, RA_BYTES) == (int)RA_BYTES ? 0 : -1;
}

/* Lock held: the group is in the ring (or, ok 0, reading ahead stops for good). */
void u360_ra_end(int group, int ok) {
    if (!ok) { active = 0; positions = 0; low = head = 0; u360_ra.failed = 1; return; }
    if ((unsigned)group * RA_GROUP != head) return;   /* the stream was moved while it was read */
    head += RA_GROUP;
    if (head > positions) head = positions;
}

/* The page's first position at or past from in the stream, or RA_NONE. */
static unsigned find(unsigned page, unsigned from) {
    unsigned a = 0, b = positions;
    while (a < b) {
        unsigned m = (a + b) / 2, p = sorted[2 * m];
        if (p < page || (p == page && sorted[2 * m + 1] < from)) a = m + 1; else b = m;
    }
    return a < positions && sorted[2 * a] == page ? sorted[2 * a + 1] : RA_NONE;
}

/* Lock held: a read of the pack. RA_HIT: copied. RA_WAIT: the reader is on its way there (ask again once it has read
 * another group). RA_MISS: to be read from the pack itself. */
int u360_ra_read(int pack, unsigned long long off, void* buf, unsigned len) {
    unsigned a, b, p, far_at = RA_NONE, most = 0;
    int wait = 0, miss = 0;
    if (!u360_ra_ready() || positions == 0 || pack < 0 || pack > 3 || pack_size[pack] == 0 || len == 0) return RA_MISS;
    if (off + len > pack_size[pack]) return RA_MISS;
    a = (unsigned)(off / RA_PAGE);
    b = (unsigned)((off + len - 1) / RA_PAGE);
    for (p = a; p <= b; p++) {
        unsigned key = (unsigned)pack << 28 | p, at = find(key, low);
        if (at == RA_NONE) at = find(key, 0);
        if (at == RA_NONE) { miss = 1; continue; }
        if (at < low) { miss = 1; if (at < far_at) far_at = at; continue; }
        if (at < head) { if (at >= most) most = at + 1; continue; }
        if (at < head + RA_NEAR) { wait = 1; if (at >= most) most = at + 1; continue; }
        miss = 1;
        if (at < far_at) far_at = at;
    }
    if (miss) {
        if (far_at != RA_NONE) {
            lost = lost && far_at + RA_NEAR >= lost_at && far_at < lost_at + RA_AHEAD ? lost + 1 : 1;
            lost_at = far_at;
            if (!active || lost >= RA_LOST) {
                /* the first page asked for, or the load goes on elsewhere: the stream from there */
                head = low = used = far_at / RA_GROUP * RA_GROUP;
                if (active) u360_ra.jumps++;
                active = 1;
                lost = 0;
            }
        }
        u360_ra.misses++;
        u360_ra.miss_bytes += len;
        return RA_MISS;
    }
    if (most > used) used = most;   /* the reader goes on past these */
    if (wait) {
        if (!active) { active = 1; lost = 0; }
        return RA_WAIT;
    }
    lost = 0;
    {
        unsigned char* out = (unsigned char*)buf;
        unsigned left = len, in = (unsigned)(off % RA_PAGE);
        for (p = a; p <= b; p++) {
            unsigned n = RA_PAGE - in, at = find((unsigned)pack << 28 | p, low);
            if (n > left) n = left;
            memcpy(out, ring + (at % RA_RING) * RA_PAGE + in, n);
            out += n; left -= n; in = 0;
        }
    }
    u360_ra.hits++;
    u360_ra.hit_bytes += len;
    return RA_HIT;
}
