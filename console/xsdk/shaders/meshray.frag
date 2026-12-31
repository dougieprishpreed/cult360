#version 450
// Effects/AlphaTowardsCamera_Additive (item mode 55: the rooms' god rays), added onto the picture: the game's program
// multiplies the texel by its own alpha, and its blend multiplies by the result's alpha (the texel's squared) again. The
// fade towards the camera and the tint come in the corners' colours (ConsoleHost3D.LightRay).
layout(location = 0) in vec4 v_color;
layout(location = 1) in vec2 v_uv;
layout(location = 2) in vec4 v_blend;
layout(set = 0, binding = 0) uniform sampler2D g_tex;
layout(location = 0) out vec4 o_color;
void main() {
    vec4 t = texture(g_tex, v_uv);
    float a = t.a * t.a * t.a * v_blend.a;
    o_color = vec4(t.rgb * v_color.rgb * a, 0.0);
}
