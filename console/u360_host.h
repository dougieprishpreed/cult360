/* The console host boundary (C89): what the translated player calls
 * (u360_imports.c turns its "u360" wasm imports into these), and what a
 * platform layer implements: host_native.c on the PC (headless checks of
 * the translated C), xsdk/main.cpp on the Xbox 360.
 *
 * The frame's draw list (u360_frame, below) is written by the glue in the
 * host's own byte order, its vertices already in the GPU's layout: from
 * ConsoleHost's draw_view/draw_item calls, or, with U360_DRAW=managed
 * (a PC check), from the little-endian list ConsoleHost writes itself:
 *   u32 'CHF1', u32 views
 *   view: f32 x y w h, u32 clear, f32 r g b a, u32 items
 *   item: i32 texture (-1 none), u32 mode, f32 blend r g b a, u32 vertices
 *         vertex: f32 x y u v, u8 r g b a      (a triangle list; the
 *         colour already times the renderer colour for modes 0 and 5)
 * Positions are screen pixels, origin bottom-left (Unity's); uv has v = 0
 * at a texture's first stored row. Modes: 0 texel * colour, 1 screen,
 * 2 multiply, 3 overlay (blend colour = renderer colour), 5 SDF text,
 * 6 light ray (the item's extra textures and floats), 7 a sprite mask's
 * stencil write (item.stencil). */
#ifndef U360_HOST_H
#define U360_HOST_H

#include <stddef.h>

#ifdef __cplusplus
extern "C" {
#endif

typedef struct u360_pad {
    unsigned short buttons; /* XInput bits */
    short lx, ly, rx, ry;
    unsigned char lt, rt;
} u360_pad;

/* ---- the platform layer ---- */

/* Start of a frame: 0 ends the game loop. */
int u360_plat_frame_begin(void);
/* The host's tallies since the last call (the player's per-scene summaries), up to
 * U360_HOST_STATS u32s: frames, GPU-timed frames, GPU ms in all, render textures,
 * effects, screen, fence wait, present, host part (the frame's work before present),
 * texture loads, uploads (those times ms x 100), textures loaded, fill on the screen
 * and in render textures (screens x 100), draws, passes, audio underruns, texture MB
 * now, free MB now, slow host parts, textures loaded that weren't read ahead, textures
 * loaded that had been let go before. Zero where a host has no such thing. */
#define U360_HOST_STATS 22
void u360_plat_host_stats(unsigned* out, int n);
/* Fills *out for pad 0..3; 0 if it is not connected. */
int u360_plat_pad(int index, u360_pad* out);
/* U360_STORE_CHECK (console/w2c2/w2c2_base.h): the guest stored count bytes at address, outside its linear memory of
 * memory bytes, from the generated code at caller. The platform logs it and does not return (the store is not made). */
void u360_plat_wild_store(unsigned address, unsigned count, unsigned memory, void* caller);   /* count 0: not known */
/* A vertex as the GPU reads it (24 bytes): position in screen pixels from
 * the bottom left, uv, the vertex colour and the item's blend colour, 8 bits
 * each by address (r g b a). The shaders take texel * colour * blend for
 * modes 0 and 5; for the blend modes (1-3) blend.rgb is the renderer colour
 * and the alpha is colour.a * blend.a. */
typedef struct u360_vertex {
    float x, y, u, v;
    unsigned char color[4], blend[4];
} u360_vertex;

/* Render textures (what a camera or a blit drew this frame) as textures:
 * U360_RT_BASE + the engine's number for one (Effects.TargetId). */
#define U360_RT_BASE 0x40000000
/* A graded camera's picture (a view with clear bit 16) is drawn at this scale, for the light over 1 the game's half floats
 * keep and its grade goes by (room.frag, grade.frag; ConsoleHost3D.PictureScale is the same number). */
#define U360_PICTURE_SCALE 0.6f
/* The first texture ids are the host's own (the boot's loading icon: u360_shot.h); the glue numbers the game's from here. */
#define U360_HOST_TEXTURES 16

/* An item: its texture (-1 none), mode, vertices (a triangle list) and their
 * screen box (x0 > x1 when not worked out: drawn wherever it lands).
 * Modes (Unity360.Engine Effects): 0 sprite, 1 screen, 2 multiply, 3
 * overlay, 5 SDF text, 6 light ray, 7 sprite mask; 8 the Knight's glow, 9 the
 * Bishop's darkness, 10 the blur sprite (premultiplied over); blits, one quad
 * replacing its target: 11 copy, 12 four-tap downsample, 13 seven-tap blur,
 * 14-16 the blur with gamma (plain, two-strip, black and white), 17 the film
 * grain and colour fringes, 18 the seven-tap blur with its alpha blurred; 19
 * Sprites/Color/Overlay (premultiplied over);
 * 20-34 the game's alpha masks, stencil masks and Unity's Screen and Hard
 * Light blend modes, each drawn in its passes (params 0 _Amount, or 1 for
 * Hard Light), 35 MonochromeNoBlack; 36-38 Honey, IceCubes and Unity's
 * Overlay blend mode (textures[0] the grab of the target behind them). */
typedef struct u360_item {
    int texture;
    unsigned mode, first, count;
    float x0, y0, x1, y1;
    /* mode 6 (Cuphead/Sprites/LightRay): its shadow and sky glow textures
     * (-1 none) and params 0-2 its material's t, textureWidth, textureSpeed;
     * mode 17: textures[0] the film grain's overlay; modes 8-17: the effect's
     * values (Effects.cs); mode 51 (the logo effect): sixteen */
    int textures[2];
    float params[16];
    /* sprite masks: 1 adds one to the stencil, 2 takes one away (mode 7, the
     * mask's sprite: texel alpha at or above the blend alpha, no colour); 3
     * draws where the stencil is 1 or more, 4 where it is 0; 0 no stencil */
    unsigned stencil;
    /* modes 40-44 drawn from a mesh kept on the GPU (u360_gpu_meshes): its id + 1 (0: the item's vertices are in
     * u360_frame.vertices3d), first/count its index range; block its draw's constants in u360_frame.blocks3d
     * (U360_BLOCK3D floats), env its view's lights and fog in u360_frame.envs3d (U360_ENV3D floats) */
    unsigned mesh, block, env;
    /* bit 0: sample the texture's nearest texel (its FilterMode.Point: most of CloverPit's, the PS1 look), else bilinear;
     * bits 1-2 its U and V repeat; bits 4-5 (GPU mesh items) the faces culled: 1 back, 2 front (Unity's winding) */
    unsigned filter;   /* bit 6 (modes 56-59): the scene program's long form (scenelong.frag) */
    /* UGUI's masks (a Mask's graphic writes the stencil, its children test it, a last draw puts it back): 0 none, else
     * U360_UI_STENCIL | the compare op (bits 0-2, Vulkan's numbers) | the pass op (3-5: 0 keep, 1 zero, 2 replace) |
     * the reference << 8 | the read mask << 16 | the write mask << 24. A mode 7 item with it writes the stencil alone. */
    unsigned uistencil;
} u360_item;
#define U360_UI_STENCIL 0x80u

/* Mode 66 (room.frag), a whole picture's: texture a camera's, textures[0] its colour tables, in its u360_fx the tables again,
 * U360_ITS_DEPTH and the ground's map; drawn as mode 60 where that can't be. Mode 67 (shadow.frag), a mesh item into that map.
 * Mode 68 (paper.frag), a whole picture's: two palettes and the tile of its grain and pattern. Mode 69 (uilines.frag), a canvas
 * item's: the noise, the lines, the mask. */
#define U360_ITS_DEPTH (-2)
/* Items of modes 52 (2D), 53 and 54 (3D, the second writing depth): Cult of the Lamb's COTL/FX_ParticleMaster_A
 * shaders (particle.frag, particlepolar.frag). item.block is its place in u360_frame.fx: the gradient's, noise A's and
 * noise B's textures (-1 none: white) and the fragment program's seven vectors (ParticleFx.cs). */
typedef struct u360_fx {
    int textures[3];
    float v[28];
} u360_fx;

/* A view: its rect in its target's pixels (from the bottom left), clear (1
 * the colour, 2 depth and stencil, 4 go on in the target with what it held:
 * after a grab's copy, 8 its depth is read after it: mode 66) and colour, its items; the target: 0 the
 * screen, else a render texture's number (U360_RT_BASE + it as a texture),
 * tw x th pixels, cleared with alpha a. */
typedef struct u360_view {
    float x, y, w, h;
    unsigned clear;
    float r, g, b;
    unsigned first_item, items;
    unsigned target, tw, th;
    float a;
} u360_view;

/* A 3D vertex (32 bytes): clip space (Unity's: y up, z -w..w), uv, the lit colour and the blend
 * colour (rgb white; alpha the cutoff for mode 42). Items of modes 40-43 take theirs from
 * u360_frame.vertices3d: 40 opaque, 41 alpha blended, 42 cut out, 43 additive, 44 SDF text. */
typedef struct u360_vertex3d {
    float x, y, z, w, u, v;
    unsigned char color[4], blend[4];
} u360_vertex3d;

/* A mesh the glue keeps (mesh_data), as the GPU path's vertex shader (u360_mesh.vert) reads it once copied: n
 * vertices, ni u32 indices; pos and nrm 3 floats a vertex (nrm NULL: none), uv 2 (NULL: none), col 4 bytes (NULL:
 * white). version changes with its data. */
typedef struct u360_mesh3d {
    unsigned version, n, ni;
    const float* pos;
    const float* nrm;
    const float* uv;
    const unsigned char* col;
    const unsigned* idx;
} u360_mesh3d;
/* The mesh of that id, or NULL. */
const u360_mesh3d* u360_mesh3d_at(unsigned id);
/* Set by the platform before the player starts: 1 draws meshes from GPU copies, transformed, lit and fogged in the
 * vertex shader (items with mesh != 0); 0 transforms them on the CPU into u360_frame.vertices3d. */
extern int u360_gpu_meshes;
/* A GPU mesh draw's constants (u360_mesh.vert's Draw block): 16 the model-view-projection (column-major, the
 * camera's rect folded in), 12 the world matrix's rows 0-2, 4 the tint, 4 params (lit, additive, the blend alpha,
 * 1 when the mesh has no normals). */
/* From 44 nothing. The scene program's draws (modes 56-59, u360_scene.vert) hold its 32 values from 32 instead
 * (Unity360.Engine's SceneLook): lit, the light's factor, the colour left as it is (else times its alpha), the cutoff; a
 * fixed normal and 1 to use it; the fill's rgb and alpha; woods, fog, cut below the ground, desaturation; the woods' colour
 * of its own and 1 to use it; the fade: on, by the distance below the player, threshold, smoothness; 1 / the camera's
 * fade distance, the radial offset, 1 off while the occlusion is, 1 with the height over the player; 0, 1 without normals. */
#define U360_BLOCK3D 64   /* + 36-39 TextMesh Pro: edge, sharpness/255 in quarter steps, uv offset; 40 the underlay (vertex rgb white) */
/* A view's lights and fog for those draws (the Env block): ambient rgb + fog mode (0 off, 1 linear, 2 exp,
 * 3 exp2); fog a, b (linear: f = a w + b), density, 0; fog colour rgb, 0; snap grid, 1 / grid, 0, 0; 8 light
 * positions (xyz, w 1 directional: xyz towards it); 8 light colours (rgb, w range). */
#define U360_ENV3D 136   /* from 104 the scene program's (SceneLook.Env); + 96-99 the eye and the angle a pixel spans, 100-103 the eye's clip position (PS1Shader's depth offset) */

/* An item of the loading screen that moves by itself: it turns about (x, y), in pixels, rate degrees a second (towards
 * +y from +x); its particle shader's noises scroll (u360_fx.v 6, 7 and 10, 11), scroll of their widths a second. */
typedef struct u360_spin {
    unsigned item;
    float x, y, rate, scroll[4];
} u360_spin;
#define U360_SPINS 12

typedef struct u360_frame {
    const u360_view* views;
    unsigned view_count;
    const u360_item* items;
    unsigned item_count;
    const u360_vertex* vertices;
    unsigned vertex_count;
    const u360_vertex3d* vertices3d;
    unsigned vertex3d_count;
    const float* blocks3d; /* U360_BLOCK3D floats an item (u360_item.block) */
    unsigned block3d_count;
    const float* envs3d; /* U360_ENV3D floats a view's lights and fog (u360_item.env) */
    unsigned env3d_count;
    const u360_fx* fx; /* the particle shader's draws (u360_item.block) */
    unsigned fx_count;
    double build_ms; /* the glue's time writing it */
    unsigned loading; /* the game's loading screen is up: 0 if not (u360_shot.h) */
    unsigned cover;   /* its black image's item + 1 (0: not found): nothing before it shows */
    const u360_spin* spins; /* its items that move, as they stood spin_age_ms ago */
    unsigned spin_count;
    double spin_age_ms;
} u360_frame;

/* The frame's draw list (valid during the call). */
void u360_plat_draw(const u360_frame* frame);
/* Waits until the platform has done with the last frame handed to u360_plat_draw (a render thread may still be
 * drawing it): before the glue changes what a frame reads in place (its meshes). */
void u360_plat_render_wait(void);
/* The locked 30 (ConsoleHost.LockedThirty): whether the platform draws a frame in between this one and the next (on:
 * the game asks; 0: it doesn't, or it was turned off), and that frame: the one just drawn with each item's vertices
 * moved by shifts (x, y per item, in pixels: half the item's move since the last frame), drawn at the vblank between
 * this frame and the next. */
int u360_plat_tween(int on);
void u360_plat_draw_tween(const u360_frame* frame, const float* shifts);
/* Texture id is the converted texture <key> (GameData/ctex/<key>.ctx). */
void u360_plat_texture_file(int id, const char* key);
/* A level's page whose stored bytes the host keeps in its memory, not decoded (RenderList.FillAhead, under the
 * hourglass): drawn later, it decodes from there instead of the drive. */
void u360_plat_texture_guess(int id);
/* Whether the read-ahead was held back for want of memory lately (the learned read-ahead then asks less far). */
int u360_plat_texture_tight(void);
/* Image effects over nothing folded away (u360_imports.c): 0 leaves every view as the game made it (set before the
 * player starts). u360_fold_counts: views left out, passes made clears, sprites left out, frames that had any. */
extern int u360_fold_effects;
/* The PC host's trace of what each atlas page's sprite triangles read (u360_imports.c, U360_TRACE_COVER): the path, and
 * its writing at exit. */
extern const char* u360_cover_path;
void u360_cover_write(void);
unsigned u360_fold_counts(unsigned* cleared, unsigned* items, unsigned* frames);
/* Texture id is likely drawn soon: read it ahead if memory allows (never waited for). wanted: a sprite near
 * the view or a frame of a clip on screen (room is made from textures not drawn lately); else a guess (an
 * atlas the game loaded, the other pages of one drawn): only its stored bytes are kept, and only with room. */
void u360_plat_texture_prefetch(int id, int wanted);
/* Texture id is among the pages a scene's plays drew in its first seconds (its learned list): read under its hold
 * ahead of every other ask, room made from what the last frames didn't draw and isn't one of these. -1: a new scene,
 * the last one's no longer kept as such. */
void u360_plat_texture_first(int id);
/* Textures being read or waiting to be (the loader's jobs and the read-ahead asked for): the boot's hold. */
int u360_plat_textures_pending(void);
/* A new scene's read-ahead begins (1: what the last frames didn't draw counts as old, room made from it) or ends
 * (0: what it asked for is read). */
void u360_plat_textures_scene(int begin);
/* Textures the last frame drew that weren't loaded yet (it waited for them): the level hold's end. */
int u360_plat_textures_waited(void);
/* The platform's free memory in MB (ChobFile reads a file whole only while there is room). */
int u360_plat_free_mb(void);
/* Texture id's pixels (run-time textures: font atlases), BGRA rows. */
void u360_plat_texture_pixels(int id, int width, int height, const unsigned char* bgra);
/* Mixed audio: frames of 48 kHz stereo, interleaved little-endian floats
 * (unclamped; the platform clamps where it hands them on). */
void u360_plat_audio(const unsigned char* f32le, int frames);
/* The same from the host's own mixer (u360_ogg.c): native floats. */
void u360_plat_audio_native(const float* lr, int frames);
/* Mixed frames the platform holds that haven't been played yet (-1: no output that plays in real time):
 * the player mixes enough each frame to keep a little ahead (ConsoleHost.AudioLead). */
int u360_plat_audio_queued(void);
/* The player's stdout and stderr. */
void u360_plat_log(const char* text, size_t len);

/* ---- the glue ---- */

/* Instantiates the translated player under the wasm runtime with root_dir
 * mounted as "/", then runs its main on a guest thread (stack_mb of native
 * stack, Xbox 360 hardware thread hw_thread or -1) and waits for it. The
 * platform layer's functions are called from that thread. Returns the
 * exit code (>= 1000: a trap). */
int u360_run(const char* root_dir, int argc, const char* const* argv, unsigned memory_mb, unsigned stack_mb,
              int hw_thread);
/* u360_run in two steps: the runtime and the module's memory first (on the
 * console before anything else allocates: xsdk's heap takes the free
 * address space at its first growth), then the guest thread. */
int u360_prepare(const char* root_dir, int argc, const char* const* argv, unsigned memory_mb);
int u360_start(unsigned stack_mb, int hw_thread);
/* The folder the guest's "/" is (u360_ogg.c opens clips under it). */
void u360_ogg_root(const char* root_dir);
/* That folder (u360_video.c opens the converted videos under it). */
const char* u360_ogg_root_dir(void);
/* The audio's memory: decoded clips, their KB and peak KB, open and kept compressed KB, stream buffer KB,
 * open decoders (u360_ogg.c). */
void u360_audio_memory(unsigned out[7]);
/* The platform's audio thread, its output running low before the game's next mix: the last mix's voices
 * mixed on for frames more, straight to u360_plat_audio_native; the frames, or 0 (the game is mixing,
 * or nothing plays). */
int u360_mix_extend(int frames);
/* All the frames u360_mix_extend has mixed on. */
unsigned long long u360_mix_carried(void);
/* Staged names (tools/stage_console.py): on the console, converted textures
 * and clips are <folder>/XX/YYYYYYYY.CTX/.OGG, XX the top byte and YYYYYYYY
 * the low word of FNV-1a 64 of the file's key, so no folder holds thousands
 * of long names (FAT32 scans a folder from the start for every open). The
 * console host sets u360_staged_names; the PC reads the loose files. */
extern int u360_staged_names;
/* How much a console run measures (the console host sets them from files next to default.xex). By
 * default the player times its phases (U360_PROFILE=1) and the host keeps its tallies; per-script
 * timing and the host's per-texture and slow-part lines cost the twenty-eighth run a third of its
 * hitches (quiet 17.7 per 1,000 play frames against 26.5). profile.txt: all of it (U360_PROFILE=2,
 * u360_verbose); quiet.txt: the phases off too (U360_PROFILE=0); nolog.txt: as quiet, and nothing
 * written to the log after its first lines (u360_nolog: to judge by feel what logging at all costs). */
extern int u360_quiet, u360_verbose, u360_nolog;
/* 0 in a release build (U360_RELEASE): the periodic diagnostic lines (HOST, GPU, alive, the frame reports) are left out
 * of the log; start-up, loads, saves, errors and exceptions are still written. */
extern int u360_diag;
/* "XX/YYYYYYYY" and a NUL (12 bytes) for the len bytes of key. */
void u360_staged_name(const char* key, size_t len, char* out);
/* FNV-1a 64 of key as two words. */
void u360_fnv64(const char* key, size_t len, unsigned* hi, unsigned* lo);

/* GameData packs (u360_pack.c, tools/stage_console.py): <root>/GameData/
 * <name>0.PAK, 1, ... opened once, entries found by key and read at any
 * offset (LZ4 entries decoded). Guest thread only. */
typedef struct u360_pack_entry {
    int file;
    unsigned offset, stored, size;
} u360_pack_entry;
/* The pack (>= 0), or -1 when there is no <name>0.PAK. */
int u360_pack_open(const char* root, const char* name);
/* 1 and *out for the entry with this key, 0 if there is none. */
int u360_pack_find(int pack, const char* key, size_t len, u360_pack_entry* out);
/* A reader's own buffers and chunk cache: one per thread that reads packs (the
 * game thread uses the default one through u360_pack_read; the host's texture
 * loader thread has its own). Packs are only ever read from one thread each. */
typedef struct u360_pack_reader u360_pack_reader;
u360_pack_reader* u360_pack_reader_new(void);
int u360_pack_read_with(u360_pack_reader* r, const u360_pack_entry* e, unsigned from, void* dst, unsigned n);
/* The texture loader's reads through u360_pack_read_with: drive time, bytes, decode time (a clock the host sets). */
extern double (*u360_pack_clock)(void);
extern double u360_pack_read_ms, u360_pack_decode_ms;
extern unsigned long long u360_pack_read_bytes;
/* The entry's bytes as stored (e->stored of them: its LZ4 chunks and their table) into dst; 0 on success. */
int u360_pack_read_stored(const u360_pack_entry* e, void* dst);
/* Bytes from..from+n of the entry out of a copy of its stored bytes (u360_pack_read_stored) in memory,
 * the reader's chunk buffer for a chunk taken in part; 0 on success. */
int u360_pack_decode_stored(u360_pack_reader* r, const u360_pack_entry* e, const unsigned char* stored, unsigned from, void* dst, unsigned n);
/* Bytes [from, from + n) of the entry into dst: 0, or -1 on a bad read. */
int u360_pack_read(const u360_pack_entry* e, unsigned from, void* dst, unsigned n);
int u360_lz4_decode(const unsigned char* src, unsigned srclen, unsigned char* dst, unsigned dstlen);
/* The module's data segments (u360_pack.c): the file they are read from at start (default
 * <root>/GameData/PLAYER.DAT, set by u360_prepare unless the host named one), segment index's stored bytes
 * decoded into dst (0, or -1 with a log line), and the file closed once the module is made. */
void u360_player_data_at(const char* path);
void u360_player_data_default(const char* root);
int u360_player_data(unsigned index, unsigned stored, unsigned fnv, unsigned char* dst, unsigned size);
void u360_player_data_close(void);
/* The textures' pack, opened by u360_prepare when the root has CTEX0.PAK
 * (-1 otherwise: the PC reads GameData/ctex's loose files). */
extern int u360_ctex_pack;
/* Items drawn from an atlas page that no sprite rectangle held (kept on the halved page). */
unsigned u360_remap_misses(void);
/* The sprite table's atlas pages (and its sprites' boxes, sprite pages). */
unsigned u360_remap_counts(unsigned* boxes, unsigned* targets);
/* The player's linear memory, in KB (committed as it grows). */
unsigned u360_memory_kb(void);
/* Items kept on their atlas page because they reach beyond their sprite's copied texels (ctexmap version 2). */
unsigned u360_remap_guarded(void);

/* A whole file to write (the game's save, at a host path; the bytes are the caller's: copied before this returns).
 * The console writes it on another thread and makes any later open of a save file wait for it. 1 if taken; 0 if
 * not (the caller then writes it through the runtime's files, as the game always did). */
int u360_plat_file_write(const char* path, const void* data, size_t n);

/* The collector's memory (u360_imports.c): linear memory pages the player doesn't use for now, given back to
 * the platform (n bytes at p, whole 64 KB pages), and taken again, zeroed, before the player touches them. Both 0
 * when done. u360_gc_memory: KB given back now (reserved_kb: the collector's blocks; fails: calls that failed).
 * u360_gc_memory_off: 1 leaves the pages the player's (set before the player starts). */
int u360_plat_memory_decommit(void* p, size_t n);
int u360_plat_memory_commit(void* p, size_t n);
unsigned u360_gc_memory(unsigned* reserved_kb, unsigned* fails);
extern int u360_gc_memory_off;
/* Set while the collector's new block grows the linear memory (u360_imports.c u360_gc_grow): a platform whose growth
 * hook can leave the new pages uncommitted does so and sets u360_growth_left. */
extern int u360_growth_bare, u360_growth_left;
extern unsigned u360_gc_grown_blocks;
void u360_gc_owners(unsigned* bare_kb, unsigned* kept_kb, unsigned* committed_kb);
/* Moves the player's buffered stdout into the log now. One thread drains:
 * each frame unless the host clears u360_frame_drain and drains itself. */
void u360_drain_output(void);
/* What the clip reader's thread is doing (the heartbeat's, a stall's report). */
extern volatile const char* u360_clip_reader_stage;
extern int u360_frame_drain;

/* Little-endian readers for the draw list. */
static unsigned u360_u32(const unsigned char* p) {
    return (unsigned)p[0] | ((unsigned)p[1] << 8) | ((unsigned)p[2] << 16) | ((unsigned)p[3] << 24);
}
static float u360_f32(const unsigned char* p) {
    union { unsigned u; float f; } v;
    v.u = u360_u32(p);
    return v.f;
}

#ifdef __cplusplus
}
#endif

#endif
