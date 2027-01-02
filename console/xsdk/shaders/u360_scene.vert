#version 450
// Cult of the Lamb's scene shaders (Unity360.Engine's SceneLook; u360_scene_vs in u360_draw3d.inc is the same arithmetic):
// the room's light on the vertex, and what the fades need a pixel (scene.frag, scenelong.frag).
// xost: as u360_mesh.vert says; no selects here.
layout(location = 0) in vec3 a_pos;
layout(location = 1) in vec3 a_nrm;
layout(location = 2) in vec2 a_uv;
layout(location = 3) in vec4 a_color;

layout(push_constant) uniform Target {
    vec4 viewport; // 2 / width, -+2 / height, -1, +-1: viewport.y < 0 for the screen
} T;

layout(set = 1, binding = 0) uniform Draw {
    mat4 mvp;
    vec4 w0, w1, w2;   // the world matrix's rows 0-2
    vec4 tint;
    vec4 lit;          // 1 lit, the light's factor, 1 the colour as it is (0: times its alpha), the cutoff
    vec4 fixedn;       // a normal of its own, 1 to use it
    vec4 fill;         // rgb, alpha
    vec4 on;           // woods, fog, cut below the ground, desaturation
    vec4 over;         // the woods' colour of its own, 1 to use it
    vec4 dith;         // the dithered fade: on, by the distance below the player, threshold, smoothness
    vec4 cam;          // 1 / the camera's fade distance (0 none), the radial offset, 1 off while the occlusion is, 1 with the height over the player
    vec4 more;         // y 1: the mesh has no normals; the wobble's size and steps a second
} D;

layout(set = 2, binding = 0) uniform Env {
    vec4 before[24];   // u360_mesh.vert's
    vec4 eye;
    vec4 eyeClip;
    vec4 woods;        // rgb, 1 / the height fade's spread
    vec4 height;       // its offset, the two waves' phases, the fog's start
    vec4 fog;          // 1 / its range, 1 while the occlusion is off, the dither's strength, 1 / the width in pixels
    vec4 player;       // where the player is, the wobble's clock
    vec4 spot;         // xy the player on the screen, in widths
    vec4 k0, k1;       // the light: a constant part, a part by the angle
    vec4 sun;          // towards the light, the picture's scale (U360_PICTURE_SCALE)
} E;

layout(location = 0) out vec4 v_color;
layout(location = 1) out vec4 v_uv;      // uv, the cutoff, 1 the colour as it is
layout(location = 2) out vec4 v_fill;    // the fill's rgb, 1 - its alpha
layout(location = 3) out vec4 v_light;   // the light, the desaturation
layout(location = 4) out vec4 v_h;       // the height over the fade's start in spreads, the waves' arguments, 1 / the spread
layout(location = 5) out vec4 v_woods;   // the woods' colour, on
layout(location = 6) out vec4 v_p;       // from the player, 1 fog
layout(location = 7) out vec4 v_f;       // the fog's start, 1 / its range, the camera's term, the depth under the ground where cut there
layout(location = 8) out vec4 v_s;       // the player on the screen, 1 / the smoothness, the fade's edge
layout(location = 9) out vec4 v_q;       // the dither on, 1 / the width, the height over the player

void main() {
    vec4 p = vec4(a_pos, 1.0);
    vec4 clip = D.mvp * p;
    vec3 wp = vec3(dot(D.w0, p), dot(D.w1, p), dot(D.w2, p));
    vec3 m = mix(-a_nrm, vec3(0.0, 0.0, -1.0), D.more.y);
    vec3 wn = vec3(dot(D.w0.xyz, m), dot(D.w1.xyz, m), dot(D.w2.xyz, m));
    wn = wn * inversesqrt(max(dot(wn, wn), 1e-12));
    vec3 n = mix(wn, D.fixedn.xyz, D.fixedn.w);
    float k = max(dot(n, E.sun.xyz) * 0.5 + 0.5, 0.0) * D.lit.y;
    vec3 light = mix(vec3(E.sun.w), E.k0.xyz + E.k1.xyz * k, D.lit.x);

    float s = wp.x + wp.y;
    vec3 off = wp - E.eye.xyz;
    float ct = sqrt(max(dot(off, off), 1e-12)) * D.cam.x * mix(1.0, E.fog.z, D.dith.y) + 1.0 - step(1e-6, D.cam.x);
    float out_ = D.cam.z * E.fog.y;
    float q = clamp(E.player.y - D.cam.y - D.w1.w, 0.0, 1.0);
    float edge = D.dith.z * mix(1.0, E.fog.z * q, D.dith.y) - D.dith.w * 0.5;

    float flip = mix(1.0, -1.0, step(T.viewport.y, 0.0));
    gl_Position = vec4(clip.x, clip.y * flip, (clip.z + clip.w) * 0.5, clip.w);
    v_color = a_color * D.tint;
    // the title's "doodle": the picture nudged a few times a second (sines of angles brought into a turn)
    vec2 turn = fract((a_uv * D.more.z * 2000.0 + floor(E.player.w * D.more.w)) * 0.63661977 + vec2(0.75, 0.5)) * 6.2831853 - 3.1415927;
    v_uv = vec4(a_uv + (sin(turn) - a_uv) * D.more.z, D.lit.w, D.lit.z);
    v_fill = vec4(D.fill.xyz, 1.0 - D.fill.w);
    v_light = vec4(light, D.on.w);
    v_h = vec4((-wp.z - E.height.x) * E.woods.w, s * 0.125 - E.height.y, s * 0.025 - E.height.z, E.woods.w);
    v_woods = vec4(mix(E.woods.xyz, D.over.xyz, D.over.w), D.on.x);
    v_p = vec4(wp - E.player.xyz, D.on.y);
    v_f = vec4(E.height.w, E.fog.x, mix(ct, 1.0, out_), -wp.z * D.on.z);
    v_s = vec4(E.spot.xy, 1.0 / max(D.dith.w, 0.001), mix(edge, -10.0, out_));
    v_q = vec4(D.dith.x, E.fog.w, (wp.y - E.player.y) * D.cam.w, 0.0);
}
