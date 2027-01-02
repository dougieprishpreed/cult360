#version 450
// Cult of the Lamb's UI/UI_WorldPosTexture_Lines (item mode 69; LinesFx): lines read at the pixel's place on the screen, bent by a
// slow noise, through the sprite's shape and a mask over the screen; the sprite's corners tremble three times a second.
layout(location = 0) in vec4 v_color;
layout(location = 1) in vec2 v_uv;
layout(location = 2) in vec4 v_blend;
layout(set = 0, binding = 0) uniform sampler2D g_tex;
layout(set = 1, binding = 0) uniform sampler2D g_noise;
layout(set = 2, binding = 0) uniform sampler2D g_lines;
layout(set = 3, binding = 0) uniform sampler2D g_mask;
layout(push_constant) uniform Fx {
    layout(offset = 16) vec4 p0; // one over the screen's width and height, the noise's way, its scale
    vec4 p1;                     // the lines' scale, the tremble's size, its waves, its step
} F;
layout(location = 0) out vec4 o_color;
// sin(4 x), near enough
float wave(float x) {
    float y = fract(x * 0.63661977 + 0.5) * 2.0 - 1.0;
    return 4.0 * y * (1.0 - abs(y));
}
void main() {
    vec2 s = vec2(gl_FragCoord.x * F.p0.x, 1.0 - gl_FragCoord.y * F.p0.y);   // xost reads no depth: x and y alone
    vec2 b = s * 0.5 + vec2(0.5);
    vec2 n = texture(g_noise, (b + vec2(F.p0.z)) * F.p0.w).rg;
    vec4 t = texture(g_lines, b * n * F.p1.x);
    vec2 w = vec2(wave(v_uv.x * F.p1.z + F.p1.w), wave(v_uv.y * F.p1.z + F.p1.w + 0.39269908));
    float shape = texture(g_tex, v_uv + (w - v_uv) * F.p1.y).a;
    float a = t.a * shape * shape * v_color.a * texture(g_mask, s).r;
    vec3 c = v_color.rgb;   // (v_blend: fx_vertex folds it in)
    vec3 rgb = c + (c * t.rgb - c) * clamp(c.r, 0.0, 0.5);
    o_color = vec4(rgb * a, a);
}
