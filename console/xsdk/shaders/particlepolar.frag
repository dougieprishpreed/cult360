#version 450
// Cult of the Lamb's COTL/FX_ParticleMaster_A and COTL/FX_ParticleMaster_A_UI
// (fire, glows, bullets and trails, the loading ring, the DLC logo's glow),
// from the game's own pixel programs, the noises
// in polar coordinates (POLAR_A, POLAR_B). The texture is a shape: its red, less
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

// The place itself, or the radius and the angle round a centre (the angle from
// +y, atan2(x, y), the program's own polynomial).
vec2 place(vec4 st, float polar) {
    vec2 s = v_uv * st.xy;
    vec2 q = s - F.p3.xy;
    vec2 m = abs(q);
    float t = min(m.x, m.y) / max(max(m.x, m.y), 0.000001);
    float t2 = t * t;
    float at = t * (0.999866 + t2 * (-0.330299 + t2 * (0.180141 + t2 * (-0.085133 + t2 * 0.020835))));
    float turned = mix(at, 1.5707963 - at, step(m.y, m.x));
    float xn = 1.0 - step(0.0, q.x);
    float yn = 1.0 - step(0.0, q.y);
    float ang = (turned - 3.1415927 * yn) * (1.0 - 2.0 * abs(xn - yn));
    vec2 p = vec2(sqrt(dot(q, q)) * F.p3.z, ang * F.p3.w);
    return mix(s, p, polar) + st.zw;
}

void main() {
    float na = texture(g_noiseA, place(F.p1, F.p6.x) + vec2(v_blend.b)).r * 2.0;
    float nb = texture(g_noiseB, place(F.p2, F.p6.y)).r * 2.0;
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
