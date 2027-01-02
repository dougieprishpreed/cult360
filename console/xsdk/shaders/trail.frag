#version 450
// Cult of the Lamb's COTL/FX_Trail_A (the arc of a weapon), from the game's own pixel program: the mask's picture less a
// drifting noise, what is left above nothing with a soft edge, in the material's colour. Values: TrailFx.cs (u360_fx).
// (The third texture coordinate, which particles fill and meshes leave at 0, isn't here.)
layout(location = 0) in vec4 v_color;
layout(location = 1) in vec2 v_uv;
layout(location = 2) in vec4 v_blend;
layout(set = 0, binding = 0) uniform sampler2D g_tex;
layout(set = 1, binding = 0) uniform sampler2D g_mask;
layout(set = 2, binding = 0) uniform sampler2D g_noise;
layout(push_constant) uniform Fx {
    layout(offset = 16) vec4 p0; // the mask's scale and offset
    vec4 p1;                     // the noise's, with how far it has drifted
    vec4 p2;                     // _NoiseInfluence, _GlowRange, _AlphaCutoff, the exposure
    vec4 p3;                     // _Color
    vec4 p4;                     // _InnerColor
    vec4 p5;                     // the source as it is, by its own colour (else by its alpha); what is behind goes; the mask's alpha
    vec4 p6;                     // x -2: this program
} F;
layout(location = 0) out vec4 o_color;

void main() {
    vec4 m = texture(g_mask, v_uv * F.p0.xy + F.p0.zw);
    float n = texture(g_noise, v_uv * F.p1.xy + F.p1.zw).r;
    float x = mix(m.r, m.a, F.p5.w) * v_color.a - n * F.p2.x + F.p2.y;
    float s = clamp(x / F.p2.y, 0.0, 1.0);
    s = s * s * (3.0 - 2.0 * s);
    vec4 c = mix(F.p3 * s * v_color, F.p4, step(F.p2.y, x) * F.p4.w);
    if (min(x, c.a - F.p2.z) < 0.0) discard;
    c.rgb *= v_color.rgb;
    vec3 rgb = c.rgb * F.p2.w;
    rgb *= mix(mix(vec3(c.a), rgb, F.p5.y), vec3(1.0), F.p5.x);
    o_color = vec4(rgb, c.a * F.p5.z) * v_blend.a;
}
