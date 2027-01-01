#version 450
// The game's scene shaders with their fades (SceneLook.cs): near the ground into the woods' colour, with a slow wave;
// into fog by the distance from the player; what stands between the camera and the player, or close to the camera, by a
// dither against a 4x4 Bayer pattern. The rest as scene.frag.
layout(location = 0) in vec4 v_color;
layout(location = 1) in vec4 v_uv;
layout(location = 2) in vec4 v_fill;
layout(location = 3) in vec4 v_light;
layout(location = 4) in vec4 v_h;
layout(location = 5) in vec4 v_woods;
layout(location = 6) in vec4 v_p;
layout(location = 7) in vec4 v_f;
layout(location = 8) in vec4 v_s;
layout(location = 9) in vec4 v_q;
layout(set = 0, binding = 0) uniform sampler2D g_tex;
layout(location = 0) out vec4 o_color;
float soft(float x) { return x * x * (3.0 - 2.0 * x); }
// 0.5 sin(2 pi x) + 0.5, near enough
float wave(float x) { return soft(abs(fract(x - 0.25) * 2.0 - 1.0)); }
float two(vec2 a) { vec2 b = floor(a); return fract(dot(b, vec2(0.5, b.y * 0.75))); }
void main() {
    vec4 t = texture(g_tex, v_uv.xy);
    vec4 c = t * v_color;

    // the dithered fade: by how far the pixel is from the player on the screen, and by the camera's distance
    vec2 at = gl_FragCoord.xy * v_q.y - v_s.xy;
    float near = clamp((2.0 * sqrt(max(dot(at, at), 1e-9)) - v_s.w) * v_s.z, 0.0, 1.0);
    float f = min(soft(near) + clamp(v_q.z, 0.0, 1.0), 1.0) * clamp(v_f.z, 0.0, 1.0);
    vec2 px = gl_FragCoord.xy;
    float bayer = (4.0 * two(px * 0.5) + 16.0 * two(px) + 1.0) * 0.0588235;
    float keep = mix(1.0, c.a * f - bayer, v_q.x);
    if (min(min(c.a - v_uv.z, keep), v_f.w) < 0.0) discard;

    vec3 rgb = mix(c.rgb, vec3(dot(c.rgb, vec3(0.299, 0.587, 0.114))), v_light.w);
    rgb = (rgb * v_fill.w + v_fill.rgb * t.a) * v_light.rgb;

    float a = soft(clamp(v_h.x - 0.5 * v_h.w * wave(v_h.y), 0.0, 1.0));
    rgb = mix(rgb, v_woods.rgb, (1.0 - a) * v_woods.w);
    float b = soft(clamp(v_h.x - 3.0 * v_h.w * wave(v_h.z), 0.0, 1.0));
    vec3 far = mix(v_woods.rgb, rgb, 0.2 + 0.2 * b);
    float d = soft(clamp((sqrt(max(dot(v_p.xyz, v_p.xyz), 1e-9)) - v_f.x) * v_f.y, 0.0, 1.0));
    rgb = mix(rgb, far, d * v_p.w);
    o_color = vec4(rgb * mix(c.a, 1.0, v_uv.w), c.a);
}
