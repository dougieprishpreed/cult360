#version 450
// A light decal (decal.frag) in the Hard Light mode, what multiplies the picture of it: 2 a s p below a half of s, 2 a (1 - s) p above.
layout(location = 0) in vec4 v_color;
layout(location = 1) in vec2 v_uv;
layout(location = 2) in vec4 v_blend;
layout(set = 0, binding = 0) uniform sampler2D g_tex;
layout(location = 0) out vec4 o_color;
void main() {
    vec4 t = texture(g_tex, v_uv) * v_color * 2.0;
    o_color = vec4(vec3(0.5) + max(min(t.rgb, vec3(1.0) - t.rgb), vec3(0.0)) * t.a, 0.5);
}
