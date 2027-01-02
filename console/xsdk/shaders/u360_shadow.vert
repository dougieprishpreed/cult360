#version 450
// What casts a shadow, from above along the sun's rays, into the ground's map (item mode 67; u360_shadow_vs in
// u360_draw3d.inc is the same arithmetic): a point lands on the ground where the ray through it does; its height goes along.
// The draw's block is the one the scene's program had (u360_scene.vert); the view's: the rays' slope, the map's middle, its scale.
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
    vec4 lit;          // w the cutoff
    vec4 rest[7];
} D;

layout(set = 2, binding = 0) uniform Env {
    vec4 before[26];
    vec4 sun;          // across the ground for each unit of height; the map's middle
    vec4 map;          // xy: clip space a unit
} E;

layout(location = 0) out vec4 v_color;
layout(location = 1) out vec2 v_uv;
layout(location = 2) out vec4 v_blend;

void main() {
    vec4 p = vec4(a_pos, 1.0);
    vec3 wp = vec3(dot(D.w0, p), dot(D.w1, p), dot(D.w2, p));
    vec2 at = (wp.xy - E.sun.xy * wp.z - E.sun.zw) * E.map.xy;
    float flip = mix(1.0, -1.0, step(T.viewport.y, 0.0));
    gl_Position = vec4(at.x, at.y * flip, 0.5, 1.0);
    v_color = vec4(0.0, 0.0, 0.0, D.tint.a * a_color.a) + vec4(a_nrm * 0.0, 0.0);
    v_uv = a_uv;
    v_blend = vec4(max(D.lit.w, 0.1), clamp(-wp.z * 0.125, 0.0, 1.0), 0.0, 0.0);
}
