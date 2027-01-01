#version 450
// A lamp's glowing ball (COTL/StencilLighting_Volumetric; u360_volume_vs in u360_draw3d.inc is the same arithmetic): bright
// where its surface faces the eye, by a ramp; gone where it meets the ground (the game reads the depth buffer: here the
// ground is at z = 0), and, the ones on the screen, a quarter as strong from far away. The draw block is u360_scene.vert's,
// its eight values from lit read as: the eye in the ball's space, the strength | the eye's world z, 1 on the screen.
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
    vec4 more;         // y 1: the mesh has no normals
} D;

layout(set = 2, binding = 0) uniform Env {
    vec4 before[24];   // u360_mesh.vert's
    vec4 eye;
    vec4 eyeClip;
    vec4 woods;        // rgb, 1 / the height fade's spread
    vec4 height;       // its offset, the two waves' phases, the fog's start
    vec4 fog;          // 1 / its range, 1 while the occlusion is off, the dither's strength, 1 / the width in pixels
    vec4 player;       // where the player is
    vec4 spot;         // xy the player on the screen, in widths
    vec4 k0, k1;       // the light: a constant part, a part by the angle
    vec4 sun;          // towards the light
} E;

layout(location = 0) out vec4 v_color;
layout(location = 1) out vec4 v_uv;      // the ramp's u, the depth to the ground behind, the strength
layout(location = 2) out vec4 v_at;      // the clip x, y and w

void main() {
    vec4 p = vec4(a_pos, 1.0);
    vec4 clip = D.mvp * p;
    vec3 wp = vec3(dot(D.w0, p), dot(D.w1, p), dot(D.w2, p));
    vec3 d = D.lit.xyz - a_pos;
    float r = clamp(dot(d, a_nrm) * inversesqrt(max(dot(d, d), 1e-12)), 0.0, 1.0);
    vec3 off = wp - E.eye.xyz;
    float h = clamp((35.0 - sqrt(max(dot(off, off), 1e-12))) * 0.05, 0.0, 1.0);
    h = h * h * (3.0 - 2.0 * h) * 0.75 + 0.25;
    float flip = mix(1.0, -1.0, step(T.viewport.y, 0.0));
    gl_Position = vec4(clip.x, clip.y * flip, (clip.z + clip.w) * 0.5, clip.w);
    v_color = D.tint;
    v_uv = vec4(sqrt(max(1.0 - r, 0.0)), -wp.z * clip.w / max(wp.z - D.fixedn.x, 0.05), D.lit.w * mix(1.0, h, D.fixedn.y), 0.0);
    v_at = vec4(clip.xy, clip.w, 0.0);
}
