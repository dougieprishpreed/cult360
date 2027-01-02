#version 450
// The game's paper look (Beffio's Stylizer, item mode 68; ConsoleHost.Paper): grain on the picture, then each colour's place in
// the palette's table of 16 x 16 x 16 (its blocks side by side by red, a second row of them where the pattern asks), or
// between two palettes'. g_tile: the grain in rgb, the pattern in alpha, repeating over the screen's pixels.
layout(location = 0) in vec4 v_color;
layout(location = 1) in vec2 v_uv;
layout(location = 2) in vec4 v_blend;
layout(set = 0, binding = 0) uniform sampler2D g_tex;
layout(set = 1, binding = 0) uniform sampler2D g_first;
layout(set = 2, binding = 0) uniform sampler2D g_second;
layout(set = 3, binding = 0) uniform sampler2D g_tile;
layout(push_constant) uniform Fx {
    layout(offset = 16) vec4 p0; // the tile's repeats over the screen, the grain's place now
    vec4 p1;                     // the grain's strength, less in the light, the second row's place, the second palette's share
    vec4 p2;                     // one row of the palette, the effect's strength
} F;
layout(location = 0) out vec4 o_color;
void main() {
    vec3 c = texture(g_tex, v_uv).rgb;
    vec2 at = v_uv * F.p0.xy;
    vec3 n = texture(g_tile, at + F.p0.zw).rgb * 2.0 - vec3(1.0);
    float row = texture(g_tile, at).a * F.p1.z;
    float lum = dot(c, vec3(0.2126, 0.7152, 0.0722));
    vec3 g = clamp(c + c * n * (F.p1.x * (1.0 - F.p1.y * sqrt(max(lum, 1e-6)))), 0.0, 1.0);
    vec3 i = clamp(g * 16.0, vec3(0.5), vec3(15.5));
    vec2 t = vec2(floor(i.r) * 0.0625 + i.b * 0.00390625, row + i.g * F.p2.x);
    vec3 a = texture(g_first, t).rgb;
    vec3 b = texture(g_second, t).rgb;
    o_color = vec4(mix(c, mix(a, b, F.p1.w), F.p2.y), 1.0);
}
