#version 450
// And what Hard Light adds of its own where s is above a half: a (2 s - 1), in the picture's scale (v_blend's red).
layout(location = 0) in vec4 v_color;
layout(location = 1) in vec2 v_uv;
layout(location = 2) in vec4 v_blend;
layout(set = 0, binding = 0) uniform sampler2D g_tex;
layout(location = 0) out vec4 o_color;
void main() {
    vec4 t = texture(g_tex, v_uv) * v_color * 2.0;
    o_color = vec4(max(t.rgb * 2.0 - vec3(1.0), vec3(0.0)) * t.a * v_blend.r, 0.0);
}
