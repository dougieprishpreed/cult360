#version 450
// BlendModes' light decals over the picture in its Overlay mode, added on: below a half the picture p becomes p + 2 a s p, s the
// texel x the colour, a its alpha (blended 2 x source x destination: the source 0.5 + a s). The draw's colour comes halved.
layout(location = 0) in vec4 v_color;
layout(location = 1) in vec2 v_uv;
layout(location = 2) in vec4 v_blend;
layout(set = 0, binding = 0) uniform sampler2D g_tex;
layout(location = 0) out vec4 o_color;
void main() {
    vec4 t = texture(g_tex, v_uv) * v_color * 2.0;
    o_color = vec4(vec3(0.5) + t.rgb * t.a, 0.5);
}
