// SPDX-License-Identifier: BSD-2-Clause
// ClassicUO PerspectiveSky.fx, sampled and dithered in display space.
shader_type spatial;
render_mode unshaded, cull_disabled, depth_draw_never, fog_disabled;

uniform sampler2D clouds : hint_default_black, filter_linear, repeat_enable;
uniform sampler2D moon_albedo : filter_nearest, repeat_disable;
uniform vec3 sun;
uniform vec4 first_moon;
uniform vec4 second_moon;
uniform vec4 third_moon;
uniform vec4 first_tint;
uniform vec4 second_tint;
uniform vec4 third_tint;
uniform vec3 horizon;
uniform vec3 middle;
uniform vec3 zenith;
uniform vec3 glow;
uniform vec3 cloud_shade;
uniform vec3 cloud_light;
uniform float wind;
uniform vec3 sky_eye;
uniform float horizon_z;

varying vec3 sky_ray;
varying vec3 sky_color;
varying float cloud_fade;

void vertex() {
    // CelestialCycle and the cloud atlas use map coordinates (east, south, up).
    sky_ray = VERTEX.xzy;
    float h = (sky_ray.z - horizon_z) / (1.0 - horizon_z);
    vec3 mid = mix(horizon, middle, clamp(h * 5.0, 0.0, 1.0));
    vec3 color = mix(mid, zenith, clamp((h - 0.2) * 1.25, 0.0, 1.0));
    color *= 1.0 - clamp(-h * 2.0, 0.0, 1.0) * 0.34;
    float toward = clamp(dot(sky_ray, sun), 0.0, 1.0);
    sky_color = color + glow * (toward * toward * toward);
    cloud_fade = clamp((h - 0.015) * 13.0, 0.0, 1.0);
}

vec4 moon_disk(vec3 ray, vec4 moon, vec4 tint, float edge) {
    float alignment = dot(ray, moon.xyz);
    if (moon.w <= 0.0 || alignment <= 0.0) return vec4(0.0);
    vec3 tangent_offset = (ray - moon.xyz * alignment) / moon.w;
    float radius = length(tangent_offset);
    if (radius >= 1.0) return vec4(0.0);
    float alpha = 1.0 - smoothstep(1.0 - edge / moon.w, 1.0, radius);
    vec3 surface = tangent_offset - moon.xyz * sqrt(max(0.0, 1.0 - radius * radius));
    float phase = clamp(dot(surface, sun), 0.0, 1.0);
    vec3 right = normalize(vec3(-moon.y, moon.x, 0.0));
    vec3 up = cross(moon.xyz, right);
    vec2 uv = vec2(dot(tangent_offset, right), dot(tangent_offset, up));
    vec3 albedo;
    if (tint.w > 0.5) {
        // Two padded 512x512 discs, with a 64x64 pixel grid on each.
        vec2 disc = clamp(uv * vec2(0.5, -0.5) + 0.5, vec2(0.0), vec2(1.0));
        vec2 atlas = floor(disc * 63.0 + 0.5) * (511.0 / 63.0) + 0.5;
        atlas.x += (tint.w - 1.0) * 512.0;
        albedo = textureLod(moon_albedo, atlas / vec2(1024.0, 512.0), 0.0).rgb;
    } else {
        float basin = 1.0 - smoothstep(0.14, 0.36, length((uv - vec2(-0.27, 0.19)) * vec2(1.0, 1.28)));
        float crater = 1.0 - smoothstep(0.06, 0.14, length(uv - vec2(0.36, -0.24)));
        albedo = tint.rgb * (0.90 - 0.22 * basin - 0.19 * crater);
    }
    return vec4(albedo * (0.035 + phase * 0.965), alpha);
}

vec3 sky_stars(vec3 ray, float edge) {
    vec3 p = ray * 104.0;
    float key = dot(floor(p), vec3(127.0, 311.0, 73.0));
    vec4 seed = fract((key + vec4(0.0, 17.0, 43.0, 61.0)) * 0.1031);
    seed *= seed + 33.33;
    vec4 grain = fract(2.0 * seed * seed);
    vec3 center = 0.5 + (grain.xyz - 0.5) * 0.32;
    float radius = mix(0.059, 0.132, grain.w);
    float star = 1.0 - smoothstep(radius, radius + min(104.0 * edge, 0.12), length(fract(p) - center));
    return mix(vec3(0.64, 0.72, 0.91), vec3(0.98, 0.88, 0.70), grain.y)
        * (star * step(0.87, grain.x) * mix(0.31, 0.78, grain.w));
}

float sky_noise(vec2 pixel) {
    vec3 p = fract(pixel.xyx * 0.1031);
    p += dot(p, p.yzx + 33.33);
    return fract((p.x + p.y) * p.z) - 0.5;
}

// Intersect two curved cloud layers in map coordinates. Even grazing rays
// cross both shells and the bank stays over the same tiles during a climb.
float shell_distance(float z, float height) {
    float along = 1450.0 * z;
    return sqrt(along * along + 2900.0 * height + height * height) - along;
}

vec4 cloud_bank(vec3 ray, float jitter) {
    float base = max(12.0, 90.0 - sky_eye.z);
    float start = shell_distance(ray.z, base);
    float finish = shell_distance(ray.z, base + 32.0);
    vec2 uv = (sky_eye.xy + ray.xy * start) / 680.0 - wind * vec2(2.0, 1.0);
    vec2 span = ray.xy * ((finish - start) / 680.0);
    vec2 sunward = sun.xy * (9.0 / 680.0);
    float silver = pow(clamp(dot(ray, sun), 0.0, 1.0), 4.0);
    float opacity = 0.0;
    float tone = 0.0;
    vec2 detail = textureLod(clouds, (uv + span * 0.286) * 6.0, 0.0).gb - vec2(0.5, 0.1);
    uv += detail * 0.006;
    for (int i = 0; i < 24; i++) {
        float t = (float(i) + 0.5 + jitter * 0.85) / 24.0;
        float h = t * (0.55 + 0.45 * t);
        vec2 p = uv + span * h;
        vec2 shape = textureLod(clouds, p, 0.0).rg;
        float density = smoothstep(0.0, 0.25, shape.r - h + 0.04)
            * smoothstep(-0.04, 0.13, h - 0.16 * (1.0 - shape.g));
        float cover = textureLod(clouds, p + sunward, 0.0).r;
        float lit = smoothstep(-0.24, 0.16, h + 0.24 * sun.z - cover);
        float rim = 1.0 - smoothstep(0.0, 0.42, shape.r - h);
        float shade = clamp(0.1 + 0.36 * h + 0.24 * shape.g + 0.48 * lit +
            rim * (0.21 + silver * 0.32) + detail.x * 0.12, 0.0, 1.0);
        float contribution = (1.0 - opacity) * density * 0.30 * (0.55 + 0.9 * t);
        tone += contribution * shade;
        opacity += contribution;
        if (opacity > 0.985) break;
    }
    return vec4(mix(cloud_shade, cloud_light, tone / max(0.001, opacity)), opacity);
}

void fragment() {
    vec3 ray = normalize(sky_ray);
    float edge = max(length(dFdx(ray)), length(dFdy(ray)));
    float daylight = smoothstep(-0.16, 0.20, sun.z);
    vec2 pixel = SCREEN_UV * VIEWPORT_SIZE;
    float elevation = ray.z - horizon_z;
    vec3 color = mix(horizon, sky_color, smoothstep(0.0, 0.155, elevation));
    if (sun.z < -0.035 && cloud_fade > 0.02)
        color += sky_stars(ray, edge) * (1.0 - smoothstep(-0.26, -0.035, sun.z)) * cloud_fade;

    vec4 moon = moon_disk(ray, first_moon, first_tint, edge);
    color = mix(color, moon.rgb, moon.a * (1.0 - 0.75 * daylight));
    moon = moon_disk(ray, second_moon, second_tint, edge);
    color = mix(color, moon.rgb, moon.a * (1.0 - 0.75 * daylight));
    moon = moon_disk(ray, third_moon, third_tint, edge);
    color = mix(color, moon.rgb, moon.a * (1.0 - 0.75 * daylight));

    float transmission = 1.0;
    if (elevation > 0.0) {
        vec2 high = (sky_eye.xy + ray.xy * shell_distance(ray.z, max(36.0, 170.0 - sky_eye.z))) / 1150.0;
        float cirrus = textureLod(clouds, high - wind, 0.0).b;
        vec4 cloud = cloud_bank(ray, sky_noise(pixel));
        float fade = smoothstep(0.0, 0.12, elevation);
        float far_opacity = cirrus * fade * 0.52;
        float near_opacity = cloud.a * mix(0.64, 1.0, smoothstep(0.0, 0.32, elevation)) * fade;
        color = mix(color, mix(cloud_shade, cloud_light, 0.78), far_opacity);
        color = mix(color, cloud.rgb, near_opacity);
        transmission = (1.0 - far_opacity) * (1.0 - near_opacity);
    }

    float distance_to_sun = length(ray - sun);
    if (distance_to_sun < 0.14 && sun.z > -0.06) {
        float visibility = smoothstep(-0.06, 0.015, sun.z);
        float high_sun = smoothstep(0.0, 0.36, sun.z);
        vec3 amber = mix(vec3(1.0, 0.64, 0.40), vec3(1.0, 0.89, 0.66), high_sun);
        vec3 ivory = mix(vec3(1.0, 0.94, 0.78), vec3(1.0, 0.99, 0.94), high_sun);
        float halo = 1.0 - smoothstep(0.0, 0.14, distance_to_sun);
        float core = 1.0 - smoothstep(0.0, 0.041, distance_to_sun);
        float glare = smoothstep(0.42, 1.0, transmission);
        color = mix(color, amber, halo * halo * transmission * visibility * 0.65);
        color = mix(color, ivory, core * glare * visibility);

        float limb = edge + 0.0013;
        float disk = 1.0 - smoothstep(0.015 - limb, 0.015 + limb, distance_to_sun);
        float resolved = smoothstep(0.19, 0.52, transmission) * (1.0 - smoothstep(0.67, 0.90, transmission));
        color = mix(color, mix(amber, ivory, 0.54), disk * resolved * visibility * 0.83);
    }

    vec3 rgb = clamp(color + sky_noise(pixel.yx + 17.0) / 255.0, vec3(0.0), vec3(1.0));
    ALBEDO = OUTPUT_IS_SRGB ? rgb : mix(rgb / 12.92, pow((rgb + 0.055) / 1.055, vec3(2.4)),
        greaterThan(rgb, vec3(0.04045)));
}
