#version 450
// Cult of the Lamb's UI_UberShader: the texel, its picture nudged a few times a second ("doodle": _DOODLE_UV), toward its grey,
// then toward a colour of the material's. Not its shine, its glow map or its spin.
layout(location = 0) in vec4 v_color;
layout(location = 1) in vec2 v_uv;
layout(location = 2) in vec4 v_blend;
layout(set = 0, binding = 0) uniform sampler2D g_tex;
layout(push_constant) uniform Fx {
    layout(offset = 16) vec4 p0; // _FillColor.rgb (in the picture's scale), _FillColorLerpFade
    vec4 p1;                     // the wobble's size, its waves across the picture, its phase (both in turns), _GrayscaleLerpFade
    vec4 p2;
} F;
layout(location = 0) out vec4 o_color;
void main() {
    vec2 turn = fract(v_uv * F.p1.y + F.p1.z + vec2(0.75, 0.5)) * 6.2831853 - 3.1415927;
    vec4 c = texture(g_tex, v_uv + (sin(turn) - v_uv) * F.p1.x) * v_color * v_blend;
    vec3 rgb = mix(c.rgb, vec3(dot(c.rgb, vec3(0.333333))), F.p1.w);
    o_color = vec4(mix(rgb, F.p0.rgb, F.p0.w) * c.a, c.a);
}
