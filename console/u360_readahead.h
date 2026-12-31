/* The object packs' pages read ahead of the game (u360_readahead.c). */
#ifndef U360_READAHEAD_H
#define U360_READAHEAD_H
#ifdef __cplusplus
extern "C" {
#endif
#define RA_PAGE 32768u
#define RA_GROUP 8u        /* pages a group: 256 KB */
#define RA_RING 192u       /* pages kept: 6 MB */
#define RA_AHEAD 128u      /* of them ahead of what the game took last */
#define RA_NEAR 64u        /* a page this close ahead of the reader is waited for */
#define RA_LOST 6u
#define RA_PIECE 262144u   /* a longer read is asked for in pieces of this */
#define RA_NONE 0xFFFFFFFFu
enum { RA_HIT, RA_WAIT, RA_MISS };
/* n bytes of READS.PAK at off; 0, or not 0 */
typedef int (*u360_ra_file)(void* ctx, unsigned off, void* dst, unsigned n);
typedef struct u360_ra_stats {
    unsigned hits, misses, waits, jumps, groups;
    int failed;
    double hit_bytes, miss_bytes, read_bytes, wait_ms;
} u360_ra_stats;
extern u360_ra_stats u360_ra;
int u360_ra_open(u360_ra_file read, void* ctx, const unsigned* sizes);
int u360_ra_ready(void);
int u360_ra_next(void);
void u360_ra_begin(int group);
int u360_ra_load(int group);
void u360_ra_end(int group, int ok);
int u360_ra_read(int pack, unsigned long long off, void* buf, unsigned len);
#ifdef __cplusplus
}
#endif
#endif
