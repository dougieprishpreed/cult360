#version 450
// Cult of the Lamb's LogoDesaturate_ScreenSpace (the Massive Monster logo
// before the Devolver video), from the game's own pixel program: the colour
// comes from the material, not the texture. _Color0 goes toward a rainbow hue
// (the texel's u plus _Time.y) by _RainbowLerp, which the splash sets to 1
// on each beat of the logo's animation and eases back to 0. Over the screen,
// a simplex-noise band (its power curve from the bottom of the screen up)
// mixes in _UnderColor, rainbowed the same way. Alpha is the texel's red
// times its alpha. Times the vertex colour and the draw's colour,
// premultiplied. Values: Effects.cs, Logo.
layout(location = 0) in vec4 v_color;
layout(location = 1) in vec2 v_uv;
layout(location = 2) in vec4 v_blend;
layout(set = 0, binding = 0) uniform sampler2D g_tex;
layout(push_constant) uniform Fx {
    layout(offset = 16) vec4 p0; // _Color0.rgb, the rainbow lerp (below 0: -1 - it, _UseGrayscale off)
    vec4 p1;                     // _UnderColor.rgb, _Time.y
    vec4 p2;                     // noise x scale a pixel, noise y scale, noise offset, _MoveUV
    vec4 p3;                     // _PowerExp, _SmoothStepMin, one over the step's range, one over the screen height (-1: LogoDesaturate)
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
    // LogoDesaturate (the title's logo): by the picture's own uv, and its texel's colours
    float own = step(F.p3.w, 0.0);
    float sy = mix(1.0 - gl_FragCoord.y * F.p3.w, v_uv.y, own);   // Unity's screen position: 0 at the bottom
    float n = snoise(vec2(mix(gl_FragCoord.x, v_uv.x, own) * F.p2.x, sy * F.p2.y) + F.p2.z) * 0.5 + 0.5;
    float pw = exp2(log2(max(sy + F.p2.w, 1e-6)) * F.p3.x);
    float s = clamp((pw * (1.0 - n) - F.p3.y) * F.p3.z, 0.0, 1.0);
    s = s * s * (3.0 - 2.0 * s);
    float under = min(s * pw, 1.0);
    float over = 1.0 - pw * s;
    float gray = step(0.0, F.p0.w);   // 1: _UseGrayscale on (the under colour), 0: the texel's grey
    float lerp = mix(-1.0 - F.p0.w, F.p0.w, gray);
    vec3 hue = clamp(abs(fract(v_uv.x + F.p1.w + vec3(1.0, 0.666667, 0.333333)) * 6.0 - 3.0) - 1.0, 0.0, 1.0);
    vec4 t = texture(g_tex, v_uv);
    vec3 top = clamp(over * mix(F.p0.rgb, hue, lerp) * mix(vec3(1.0), t.rgb, own), 0.0, 1.0);
    vec3 low = mix(F.p1.rgb, min(hue + vec3(1.0, 0.0, 0.0), 1.0), lerp);
    low = mix(low, vec3(dot(t.rgb * F.p1.rgb, vec3(0.299, 0.587, 0.114))), own);
    vec3 grey = vec3(dot(hue * t.rgb, vec3(0.299, 0.587, 0.114)));
    vec3 rgb = clamp(under * mix(grey, low, gray) + top, 0.0, 1.0);
    vec4 o = vec4(rgb, mix(t.r, 1.0, own) * t.a) * v_color * v_blend;
    o_color = vec4(o.rgb * o.a, o.a);
}
