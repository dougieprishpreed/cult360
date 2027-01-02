#version 450
// Cult of the Lamb's Watercolor/Watercolor-Sprite (the goop under the title's Lamb, the dungeon doors'), from the game's own
// pixel program: the sprite's picture isn't shown; a ramp is, turned, read through a place pushed about by simplex noise and
// a cloud picture that drift over it: there where the ramp is black, in its tint. The vertices' alpha sets how far the noise
// pushes. Values: GoopFx.cs (u360_fx).
layout(location = 0) in vec4 v_color;
layout(location = 1) in vec2 v_uv;
layout(location = 2) in vec4 v_blend;
layout(set = 0, binding = 0) uniform sampler2D g_tex;
layout(set = 1, binding = 0) uniform sampler2D g_ramp;
layout(set = 2, binding = 0) uniform sampler2D g_clouds;
layout(push_constant) uniform Fx {
    layout(offset = 16) vec4 p0; // _TilingUV, how far it has drifted
    vec4 p1;                     // _CloudDensity, _BlotchSubtract, _BlotchMultiply, the fade by the player's distance
    vec4 p2;                     // _PosX, _PosY, the turn's cosine and sine
    vec4 p3;                     // the tint, _MaxAlpha
    vec4 p4;                     // the sprite's picture's scale, offset
    vec4 p5;                     // x 1: cut by the picture's alpha
    vec4 p6;                     // x below 0: this program (particle.frag's own otherwise)
} F;
layout(location = 0) out vec4 o_color;

vec3 mod289v3(vec3 x) { return x - floor(x * (1.0 / 289.0)) * 289.0; }
vec2 mod289v2(vec2 x) { return x - floor(x * (1.0 / 289.0)) * 289.0; }
vec3 permute(vec3 x) { return mod289v3((x * 34.0 + 1.0) * x); }
// 2D simplex noise as the program has it (Ashima's), in -1..1
float snoise(vec2 v) {
    vec2 i = floor(v + dot(v, vec2(0.366025403784439)));
    vec2 x0 = v - i + dot(i, vec2(0.211324865405187));
    vec2 i1 = mix(vec2(0.0, 1.0), vec2(1.0, 0.0), step(x0.y, x0.x));
    vec2 x1 = x0 + vec2(0.211324865405187) - i1;
    vec2 x2 = x0 - vec2(0.577350269189626);
    i = mod289v2(i);
    vec3 p = permute(permute(i.y + vec3(0.0, i1.y, 1.0)) + i.x + vec3(0.0, i1.x, 1.0));
    vec3 m = max(vec3(0.5) - vec3(dot(x0, x0), dot(x1, x1), dot(x2, x2)), 0.0);
    m = m * m;
    m = m * m;
    vec3 x = 2.0 * fract(p * 0.024390243902439) - 1.0;
    vec3 h = abs(x) - 0.5;
    vec3 a0 = x - floor(x + 0.5);
    m *= 1.79284291400159 - 0.85373472095314 * (a0 * a0 + h * h);
    vec3 g = vec3(a0.x * x0.x + h.x * x0.y, a0.y * x1.x + h.y * x1.y, a0.z * x2.x + h.z * x2.y);
    return 130.0 * dot(m, g);
}

void main() {
    vec2 at = v_uv * F.p0.xy + F.p0.zw;
    float n = snoise(at * F.p1.x) * 0.5 + 0.5;
    vec2 push = (texture(g_clouds, at).rg + vec2(n)) * (F.p1.y - v_color.a * F.p1.z);
    vec2 q = v_uv + push - F.p2.xy;
    vec2 r = F.p2.xy + vec2(q.x * F.p2.z + q.y * F.p2.w, q.y * F.p2.z - q.x * F.p2.w);
    vec4 s = texture(g_ramp, r);
    float a = clamp((0.1 - s.r) * 10.0, 0.0, 1.0);
    a = a * a * (3.0 - 2.0 * a) * v_color.a * F.p1.w;
    a = min(a * mix(1.0, texture(g_tex, v_uv * F.p4.xy + F.p4.zw).a, F.p5.x), F.p3.w);
    o_color = vec4((s.rgb * v_color.rgb * F.p1.w + F.p3.rgb) * (a * a), a) * v_blend.a;
}
