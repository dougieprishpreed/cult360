#version 450
// Cult of the Lamb's KeyArt/Candles (the title's flames round the Lamb): red over the pale ground, pale over the red disc. The
// game's program works it out from the screen behind (|screen - texel| less the texel, times -4.21, and the texel); here in two
// draws: 74 what the screen's green and blue leave of it (subtracted), 75 its red and alpha.
layout(location = 0) in vec4 v_color;
layout(location = 1) in vec2 v_uv;
layout(location = 2) in vec4 v_blend;
layout(set = 0, binding = 0) uniform sampler2D g_tex;
layout(location = 0) out vec4 o_color;
void main() {
    vec4 t = texture(g_tex, v_uv) * v_color;
    if (t.a + v_blend.r < 0.5) discard;
    float r = min(t.r * 1.15, 1.0);
    o_color = vec4(r, r, r, 1.0);
}
