#version 450
// The game's scene shaders without a fade: the texel x the tint, cut below the cutoff, the fill, the room's light.
layout(location = 0) in vec4 v_color;
layout(location = 1) in vec4 v_uv;
layout(location = 2) in vec4 v_fill;
layout(location = 3) in vec4 v_light;
layout(set = 0, binding = 0) uniform sampler2D g_tex;
layout(location = 0) out vec4 o_color;
void main() {
    vec4 t = texture(g_tex, v_uv.xy);
    vec4 c = t * v_color;
    if (c.a < v_uv.z) discard;
    vec3 rgb = (c.rgb * v_fill.w + v_fill.rgb * t.a) * v_light.rgb;
    o_color = vec4(rgb * mix(c.a, 1.0, v_uv.w), c.a);
}
