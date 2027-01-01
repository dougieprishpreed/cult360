#version 450
// A pool of light on the ground in the light mask (COTL/StencilLighting_DecalSprite): its texel's red x alpha, by its strength
// (halved in the vertex's 8 bits). Strength 0 empties the mask (mode 64).
layout(location = 0) in vec4 v_color;
layout(location = 1) in vec2 v_uv;
layout(location = 2) in vec4 v_blend;
layout(set = 0, binding = 0) uniform sampler2D g_tex;
layout(location = 0) out vec4 o_color;
void main() {
    vec4 t = texture(g_tex, v_uv);
    float k = t.r * t.a * v_color.a * 2.0;
    o_color = vec4(0.0, 0.0, 0.0, k);
}
