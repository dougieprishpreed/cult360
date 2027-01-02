#version 450
// The game's colour grade (Hidden/Amplify Color/PPE_MaskDual, its pass for half floats): the camera's picture (drawn at
// U360_PICTURE_SCALE) times the exposure, through two tables of 32 x 32 x 32 colours, the dark one's rows below the lit
// one's in g_overlay, by the light mask in its alpha; what is over 1 brightens the table's colour. Red: half the exposure.
layout(location = 0) in vec4 v_color;
layout(location = 1) in vec2 v_uv;
layout(location = 2) in vec4 v_blend;
layout(set = 0, binding = 0) uniform sampler2D g_tex;
layout(set = 1, binding = 0) uniform sampler2D g_tables;
layout(location = 0) out vec4 o_color;
void main() {
    vec4 t = texture(g_tex, v_uv);
    vec3 p = t.rgb * (v_color.r * v_blend.r * 3.3333333);
    vec3 c = min(p, vec3(0.999));
    vec2 at = vec2(c.r * 0.030273438 + 0.00048828125 + floor(c.b * 31.0 + 0.5) * 0.03125, (c.g * 0.96875 + 0.015625) * 0.5);
    vec3 dark = texture(g_tables, at).rgb;
    vec3 lit = texture(g_tables, at + vec2(0.0, 0.5)).rgb;
    o_color = vec4(mix(dark, lit, t.a) * max(p, vec3(1.0)), 1.0);
}
