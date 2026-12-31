#version 450
// Cult of the Lamb's COTL/FX_ParticleMaster_A and COTL/FX_ParticleMaster_A_UI
// (fire, glows, bullets and trails, the loading ring, the DLC logo's glow),
// from the game's own pixel programs. The texture is a shape: its red, less
// or times two scrolling noises, against a soft cutoff; the colour comes from
// a gradient map read along what is left. Drawn as a plain picture its black
// corners showed as a square. u360_fx has the values (ParticleFx.cs); the
// glue has worked the vertex colour into v_color (what the colour and the
// alpha are multiplied by) and v_blend (r the cutoff's factor, g the
// softness's, b added to noise A's place). Not here: displacement, banding,
// the doodle wobble, the depth fades. Values are written whole and nothing
// branches: xost.
layout(location = 0) in vec4 v_color;
layout(location = 1) in vec2 v_uv;
layout(location = 2) in vec4 v_blend;
layout(set = 0, binding = 0) uniform sampler2D g_tex;
layout(set = 1, binding = 0) uniform sampler2D g_grad;
layout(set = 2, binding = 0) uniform sampler2D g_noiseA;
layout(set = 3, binding = 0) uniform sampler2D g_noiseB;
layout(push_constant) uniform Fx {
    layout(offset = 16) vec4 p0; // the texture's scale, offset
    vec4 p1;                     // noise A's scale, offset (scrolled)
    vec4 p2;                     // noise B's
    vec4 p3;                     // polar: the centre, 2 x the radial scale, turns a radian
    vec4 p4;                     // cutoff, softness, the gradient's spread, offset
    vec4 p5;                     // noise A's influence (above 0 multiplied, below subtracted), noise B's, the colour's scale (above 1: HDR)
    vec4 p6;                     // noise A polar, noise B polar, 1 opaque, the alpha's factor (0 additive)
} F;
layout(location = 0) out vec4 o_color;

void main() {
    float na = texture(g_noiseA, v_uv * F.p1.xy + F.p1.zw + vec2(v_blend.b)).r * 2.0;
    float nb = texture(g_noiseB, v_uv * F.p2.xy + F.p2.zw).r * 2.0;
    float v0 = texture(g_tex, v_uv * F.p0.xy + F.p0.zw).r;
    float ma = max(F.p5.x, 0.0);
    float mb = max(F.p5.y, 0.0);
    float v1 = clamp(v0 * (1.0 - ma + ma * na) + min(F.p5.x, 0.0) * na, 0.0, 1.0);
    float v = clamp(v1 * (1.0 - mb + mb * nb) + min(F.p5.y, 0.0) * nb, 0.0, 1.0);   // (n - 1) written out: xost recurses without end on it
    float z = 1.0 - F.p4.x * v_blend.r;
    float w = max(F.p4.y * v_blend.g, 0.0001);
    float k = 1.0 / w;
    float lo = z - w * 0.5;
    float y = ((v - lo) * k - lo) * k;   // remapped twice, as the program does
    if (y < 0.01) discard;
    vec4 g = texture(g_grad, vec2(clamp((v + F.p4.w - z) * F.p4.z, 0.0, 1.0), 0.0));
    float a = mix(g.a * clamp(y, 0.0, 1.0) * v_color.a, 1.0, F.p6.z);
    o_color = vec4(clamp(g.rgb * v_color.rgb * F.p5.z, 0.0, 1.0) * a, a * F.p6.w);
}
