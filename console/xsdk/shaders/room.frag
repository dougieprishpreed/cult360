#version 450
// The graded picture with the room's light by place (item mode 66; ConsoleHost.RoomFx): each pixel's place in the world from
// its depth; the fill lights' strength there (the ground map's alpha, read along their axis) added to the light mask, the
// sun's shadow taken off the colour where something stands higher along its ray (the map's green, in eighths of a unit: the
// four texels round the place, each asked by itself, their answers blended), the clouds' (its red, by the place itself, twice halved; less far away), then grade.frag's.
layout(location = 0) in vec4 v_color;
layout(location = 1) in vec2 v_uv;
layout(location = 2) in vec4 v_blend;
layout(set = 0, binding = 0) uniform sampler2D g_tex;
layout(set = 1, binding = 0) uniform sampler2D g_tables;
layout(set = 2, binding = 0) uniform sampler2D g_depth;
layout(set = 3, binding = 0) uniform sampler2D g_ground;
layout(push_constant) uniform Fx {
    layout(offset = 16) vec4 fu; // of (u, v, depth, 1), each over rw's: the fill lights' place on the map
    vec4 fv;
    vec4 rw;
    vec4 rh;                     // the height, eighths of a unit
    vec4 to;                     // an eighth's way from the fills' place to the pixel's own, from that to the sun's
    vec4 left;                   // what a shadow takes of the colour; 1 / the far plane
    vec4 cloud;                  // what a cloud takes; the exposure over the picture's scale
} F;
layout(location = 0) out vec4 o_color;
void main() {
    vec4 c = texture(g_tex, v_uv);
    // the made rooms' ground writes no depth (Unity's depth texture has it through its shadow pass): a pixel nothing wrote is
    // where its ray meets height 0 (past 1 where it never does)
    float d = texture(g_depth, v_uv).r;
    float flat0 = min(-(F.rh.x * v_uv.x + F.rh.y * v_uv.y + F.rh.w) / F.rh.z, 1.0);
    vec4 q = vec4(v_uv, mix(d, flat0, step(0.99999, d)), 1.0);
    float k = 1.0 / dot(F.rw, q);
    vec2 fill = vec2(dot(F.fu, q), dot(F.fv, q)) * k;
    float e = dot(F.rh, q) * k;
    vec2 own = fill + F.to.xy * e;
    vec2 at = own + F.to.zw * e;
    float h = max(e, 0.0) + 0.025;
    vec2 l = at * 512.0 - 0.5, f = fract(l), b = (l - f + 0.5) * 0.001953125;
    vec4 g = vec4(texture(g_ground, b).g, texture(g_ground, b + vec2(0.001953125, 0.0)).g,
                  texture(g_ground, b + vec2(0.0, 0.001953125)).g, texture(g_ground, b + vec2(0.001953125)).g);
    g = clamp((g - vec4(h)) * 32.0, 0.0, 1.0);
    vec2 r = mix(g.xz, g.yw, f.x);
    float s = mix(r.x, r.y, f.y);
    float y = clamp(texture(g_ground, own).r * 2.0, 0.0, 1.0) * clamp(1.0 - k * F.left.w, 0.0, 1.0);
    // a colour stronger than the room's light gives shines by itself (flames, candles, signs), and nothing shades it; white
    // as bright (the Lamb) is shaded
    float own1 = clamp((max(c.r, max(c.g, c.b)) - min(c.r, min(c.g, c.b)) - 0.52) * 5.0, 0.0, 1.0);
    vec3 p = c.rgb * mix((vec3(1.0) - F.left.rgb * s) * (vec3(1.0) - F.cloud.rgb * y), vec3(1.0), own1) * F.cloud.w;
    vec3 i = min(p, vec3(0.999));
    float m = min(c.a + texture(g_ground, fill).a, 1.0);
    vec2 t = vec2(i.r * 0.030273438 + 0.00048828125 + floor(i.b * 31.0 + 0.5) * 0.03125, (i.g * 0.96875 + 0.015625) * 0.5);
    vec3 dark = texture(g_tables, t).rgb;
    vec3 lit = texture(g_tables, t + vec2(0.0, 0.5)).rgb;
    o_color = vec4(mix(dark, lit, m) * max(p, vec3(1.0)), 1.0);
}
