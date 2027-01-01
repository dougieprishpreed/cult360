#version 450
// Particles in BlendModes' Overlay mode over the picture: where it is below a half the picture becomes 2 x it x the texel, by
// the texel's alpha (blended 2 x source x destination: source (1 - a + 2 a s) / 2).
layout(location = 0) in vec4 v_color;
layout(location = 1) in vec2 v_uv;
layout(location = 2) in vec4 v_blend;
layout(set = 0, binding = 0) uniform sampler2D g_tex;
layout(location = 0) out vec4 o_color;
void main() {
    vec4 t = texture(g_tex, v_uv) * v_color;
    o_color = vec4(vec3(0.5 - 0.5 * t.a) + t.rgb * t.a, 0.5);
}
