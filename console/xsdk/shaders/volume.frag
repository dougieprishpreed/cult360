#version 450
// A lamp's glowing ball (u360_volume.vert): the ramp, fading at the picture's left, right and bottom edges; its colour on the
// screen, its strength alone in the light mask (the picture's alpha).
layout(location = 0) in vec4 v_color;
layout(location = 1) in vec4 v_uv;
layout(location = 2) in vec4 v_at;
layout(set = 0, binding = 0) uniform sampler2D g_tex;
layout(location = 0) out vec4 o_color;
float soft(float x) { return x * x * (3.0 - 2.0 * x); }
void main() {
    vec2 s = v_at.xy / max(v_at.z, 1e-4) * 0.5 + 0.5;
    float edge = soft(clamp(s.y * 3.030303, 0.0, 1.0)) * soft(clamp(s.x * 5.0, 0.0, 1.0)) * soft(clamp(5.0 - s.x * 5.0, 0.0, 1.0));
    float k = texture(g_tex, vec2(v_uv.x, 0.0)).r * edge * clamp(v_uv.y, 0.0, 1.0) * v_uv.z;
    o_color = vec4(v_color.rgb * k, k);
}
