#version 450
// What casts a shadow into the ground's map: its height (eighths of a unit) in the green where its texels are kept; the
// highest stays (the pipeline's MAX).
layout(location = 0) in vec4 v_color;
layout(location = 1) in vec2 v_uv;
layout(location = 2) in vec4 v_blend;
layout(set = 0, binding = 0) uniform sampler2D g_tex;
layout(location = 0) out vec4 o_color;
void main() {
    float a = texture(g_tex, v_uv).a * v_color.a;
    o_color = vec4(0.0, v_blend.y * step(v_blend.x, a), 0.0, 0.0);
}
