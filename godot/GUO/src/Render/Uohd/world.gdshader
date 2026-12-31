shader_type spatial;
render_mode cull_disabled, diffuse_lambert, specular_disabled;

uniform sampler2D art : filter_linear_mipmap_anisotropic, repeat_disable;
// Packed BC1 pages are filtered in display space in ClassicUO.
uniform sampler2D page_art : filter_linear_mipmap, repeat_disable;
uniform sampler2D page_coverage : hint_default_white, filter_linear_mipmap, repeat_disable;
uniform bool packed_page = false;
uniform bool terrain_preview = false;
uniform float grid_weight = 0.0;
uniform sampler2D hues : source_color, filter_nearest, repeat_disable;
uniform sampler2D light_data : filter_nearest, repeat_disable;
uniform sampler2D light_atlas : filter_linear, repeat_disable;
uniform sampler2D light_ramps : filter_nearest, repeat_disable;
varying vec3 scene_point;
varying vec3 reflectance;
varying float receiver;
varying vec4 mobile_flow;
uniform vec3 daylight = vec3(1.0);
uniform bool shaded = true;
uniform bool mobile = false;
// MobileMesh.fx textured finish. Opaque mobile atlases carry the linear
// specular mask in alpha after resolving any regional color overrides.
uniform vec4 mobile_half = vec4(0.0);
uniform vec2 mobile_finish = vec2(0.0);
uniform bool mobile_normal_mapped = false;
uniform float mobile_closeup = 0.0;

// Resolve coincident faces along the view ray. Keep projected XY unchanged
// so bias cannot open seams at joints or shift the silhouette while zooming.
void vertex() {
    mobile_flow = CUSTOM0;
    scene_point = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    float rank = floor(UV2.y / 128.0);
    UV2.y -= rank * 128.0;
    vec4 view = MODELVIEW_MATRIX * vec4(VERTEX, 1.0);
    float offset = rank * 0.0001;
    if (PROJECTION_MATRIX[3][3] == 0.0 && view.z < -0.001)
        view.xy *= 1.0 + offset / view.z;
    view.z += offset;
    POSITION = PROJECTION_MATRIX * view;
}

vec3 display_rgb(vec3 rgb) {
    return OUTPUT_IS_SRGB ? rgb : mix(12.92 * rgb, 1.055 * pow(rgb, vec3(1.0/2.4)) - 0.055,
        greaterThan(rgb, vec3(0.0031308)));
}

vec3 linear_rgb(vec3 c) {
    return mix(c / 12.92, pow((c + 0.055) / 1.055, vec3(2.4)), greaterThan(c, vec3(0.04045)));
}

vec3 scene_rgb(vec3 c) {
    return OUTPUT_IS_SRGB ? c : linear_rgb(c);
}

// Compatibility converts EMISSION with a cubic approximation to sRGB.
// Invert that curve for dark colours so night levels survive the round trip.
vec3 compatibility_emission(vec3 value) {
    vec3 target = linear_rgb(value);
    vec3 x = value;
    for (int i = 0; i < 3; i++) {
        vec3 approx = x * (x * (0.305306011 * x + 0.682171111) + 0.012522878);
        vec3 slope = x * (0.915918033 * x + 1.364342222) + 0.012522878;
        x += (target - approx) / slope;
    }
    return x;
}

vec4 page_sample(vec2 uv) {
    vec2 size = vec2(textureSize(page_art, 0));
    vec2 px = uv * size;
    vec2 dx = dFdx(px), dy = dFdy(px);
    vec4 c = texture(page_art, uv);
    // Take the smaller alpha so RGBA decoders never apply coverage twice.
    c.a = min(c.a, texture(page_coverage, uv).r);
    // MinLinearMagPointMipLinear. Cutout samples contribute black to the
    // bilinear sum, so restore the colour of the covered portion first.
    // A hard switch at a one-texel footprint shimmers across entire
    // faces as the orbit takes them through the minification threshold.
    float footprint = max(dot(dx, dx), dot(dy, dy));
    float point = max(grid_weight, 1.0 - smoothstep(0.7, 1.3, footprint));
    if (point > 0.0) {
        // Keep the texel centre sharp, but blend across its outer eighth
        // so a subpixel turn cannot flip a whole row to its neighbour.
        vec2 edge = floor(px + 0.5);
        vec2 sharp = edge + clamp((px - edge) * 4.0, vec2(-0.5), vec2(0.5));
        // PointClamp in FNA still chooses a mip level when a projected
        // surface recedes, especially along the short axis of a 2:1 tile.
        float level = max(0.0, floor(0.5 * log2(max(footprint, 1.0)) + 0.5));
        float span = exp2(level);
        vec2 sample_px = level > 0.0 ? (floor(px / span) + 0.5) * span : sharp;
        vec4 sample_color = textureLod(page_art, sample_px / size, level);
        sample_color.a = min(sample_color.a, textureLod(page_coverage, sample_px / size, level).r);
        c = mix(c, sample_color, point);
    }
    return vec4(scene_rgb(clamp(c.rgb / max(c.a, 1.0 / 255.0), 0.0, 1.0)), c.a);
}

// ClassicUO ElementFlow.fxh, evaluated in display space before hue lookup.
// Each resolved pixel carries its visible triangle's bind-space coordinates.
vec3 element_flow(vec3 c, int technique, vec3 point, float t, float atlas_u, float facing, out float opacity) {
    opacity = 1.0;
    vec2 p = point.xz;
    float h = point.y;
    if (technique == 1 || technique == 5) {
        // Broad revolving shadows crossed by finer eddies in object space.
        float q = h*4.8 + 2.0*t + sin(5.0*p.x + 3.0*p.y + t)*0.5;
        float wave = dot(p, vec2(cos(q),sin(q)));
        float curl = sin(7.0*wave + 6.0*h - t) + 0.46*sin(14.0*wave - 14.0*h - 2.0*t);
        float grain = sin(64.0*p.x + 41.0*p.y + 29.0*h + 0.68*curl + t)
                    * sin(39.0*p.x - 50.0*p.y + 66.0*h - 2.0*t);
        float funnel = 1.0-smoothstep(1.4,1.86,h);
        // Let the lower current drift under a finer grain around the hands.
        float limb = smoothstep(0.43,0.90,abs(p.x));
        float dust = (0.018+0.003*funnel)*curl + (0.054+0.007*limb)*grain;
        float v = (c.g-0.31)*(0.845+0.043*funnel+0.310*limb) + 0.409 + 0.035*funnel + dust;
        v += 0.078*funnel*sin(3.4*p.y-2.3*p.x+10.0*h+t+0.32*curl) + 0.055*funnel*sin(17.0*h-t+1.8*p.y+0.52*curl);
        v += funnel*(0.016 - 0.200*(1.0-smoothstep(0.09,0.48,h)));
        v -= 0.059*smoothstep(2.17,2.33,h)*(1.0-limb);
        v += (0.014 - 0.037*limb)*(1.0-funnel);
        // Mist scatters skylight even though the scenery remains visible.
        float mist = 0.23 + 0.85*v;
        c = vec3(mist-0.009,mist+0.003,mist-0.003);
        if (technique == 5)
        {
            // Two spirals travel at different rates, with a brief pale flash where they meet.
            float helix = sin(11.0*h + 2.4*wave - 3.0*t + 0.65*curl);
            float charge = smoothstep(0.44,0.99,helix);
            float arc = smoothstep(0.75,1.0,sin(21.0*h - 6.0*t + 6.5*wave + curl));
            float pulse = charge*(0.32 + 0.68*arc);
            c = vec3(0.145,0.026,0.20) + vec3(0.64,0.175,0.64)*v
                + vec3(0.14,0.035,0.18)*charge + vec3(0.25,0.23,0.25)*pulse;
        }
        float band = smoothstep(-1.15,1.22,curl+0.35*wave);
        opacity = technique == 5 ? 0.27+0.47*c.b+0.14*band :
                  0.30+0.32*clamp(v,0.0,1.0)+0.19*band;
        opacity = clamp(opacity*(0.66+0.34*smoothstep(0.02,0.43,h)),0.0,1.0);
        // Shorter paths through a rolling cloud transmit more of the background.
        // Keep the charged filaments legible when they turn across the silhouette.
        float path = smoothstep(0.09,0.68,abs(facing));
        opacity *= technique == 5 ? 0.69+0.36*path : 0.24+0.83*path;
        // Light scatters back into the dense column, away from the loose eddies.
        if (technique != 5) c += vec3(0.051) * path;
    } else if (technique == 2) {
        // ElementFlow.Discard has already cut the cool parts of the plumes.
        float column = dot(p, vec2(14.0,9.0)) + 1.5*sin(6.0*h - 4.0*t + p.y*5.0);
        float heat = 0.46*sin(column - 2.0*t + 3.0*h)
                   + 0.34*sin(13.0*h - 7.0*t - 1.3*column + p.x*7.0)
                   + 0.20*sin(23.0*h - 11.0*t + p.y*18.0 + p.x*13.0);
        // The brightest flows climb in narrow channels through a cooler sheath.
        // Use a temperature ramp to keep shadows red and the inner flame yellow.
        float plume = step(0.5,atlas_u);
        float crown = plume*smoothstep(2.1,2.47,h);
        float bell = 1.0-smoothstep(0.47,1.42,h);
        float stream = smoothstep(0.20,0.84,heat)*(1.0-smoothstep(1.42,1.83,h));
        // Diffuse rapid temperature changes inside the dense body. Keep
        // the original heat phase on the free tips and the coverage cut.
        float flutter = 0.155 + 0.61*plume;
        float fuel = c.g*0.79 + c.b*0.21 + flutter*(heat*0.114 + 0.055*stream);
        float value = (fuel-0.742)*(1.075+0.16*plume)+0.815 - 0.008*crown - 0.041*bell;
        // Preserve the hot core. The outer fingers and trailing rim cool first.
        float palm = smoothstep(0.46,1.10,abs(p.x))*(1.0-plume);
        value += 0.014*crown + 0.026*palm + 0.007*bell;
        value += (value-0.85)*(0.09*palm + 0.025*bell);
        float yellow = smoothstep(0.311,0.983,value);
        float white = smoothstep(0.522,1.090,value);
        // The shoulder mantle has a yellower core than the nearly white crown.
        white *= 1.0-(0.256+0.046*palm)*(1.0-plume)*smoothstep(0.88,1.53,h);
        white *= 1.0-0.058*bell;
        vec3 hot = vec3(0.912+0.096*yellow,0.205+0.795*yellow,0.206+0.794*white);
        // Keep some of the painted falloff as the heat field crosses a highlight.
        c = mix(hot,c*vec3(1.018,1.035,1.015),0.115+0.086*bell);
        // A broad luminous centre rolls through the narrower upward currents.
        float roll = sin(9.0*h - 2.0*t + 4.0*p.y + 1.7*flutter*heat);
        float tongue = 0.5 + (0.27+0.73*plume)*(smoothstep(-0.52,0.91,roll + 0.30*heat)-0.5);
        float veil = (0.22 + 0.11*bell) * (1.0 - 0.63*crown);
        c = mix(c, vec3(1.0,0.53+0.47*tongue,0.17+0.68*tongue), veil);
        // Cool the perimeter of the bell and let the crown carry the hottest light.
        c -= vec3(0.015,0.10,0.135)*bell*smoothstep(0.31,0.75,length(p)+0.07*roll);
        c += vec3(0.014,0.065,0.10)*crown;
        c.gb -= vec2(0.095,0.125) * (1.0-tongue) * (1.0-white*0.62);
        c.gb += vec2(0.043,0.048) + vec2(0.078,0.150) * bell;
        float rim = 1.0-smoothstep(0.06,0.69,abs(facing));
        c.gb *= 1.0-rim*vec2(0.285,0.445);
        float edge = plume*max(smoothstep(2.94,3.23,h),smoothstep(0.35,1.08,h)*(1.0-step(1.4,h)));
        float density = smoothstep(0.0,0.55,0.84-edge*(0.69-0.52*heat));
        opacity = (0.77+0.23*smoothstep(0.21,0.92,c.g)) * (1.0-0.22*rim) * (0.30+0.70*density);
        // Scatter light out of the hot tips while retaining the cool outer silhouette.
        c.gb += (0.024 + 0.042*crown)*(1.0-rim);
        // Keep rising orange folds around the base instead of white facets.
        float skirt = plume*(1.0-smoothstep(1.0,1.45,h));
        float ember = smoothstep(0.27,0.91,rim+0.22*skirt-0.24*heat);
        float fringe = (0.50+0.50*plume)*ember;
        c = mix(c,vec3(1.0,0.315+0.32*yellow,0.075+0.12*white),fringe*0.54);
        c.gb += (1.0-plume)*(1.0-rim)*vec2(0.046,0.006);
        opacity *= (1.0-0.145*rim)*(1.0-0.43*skirt*ember);
    } else if (technique == 3) {
        float r = length(p);
        float tide = sin(17.0*r - 5.0*t + p.x*3.0);
        float ripples = sin(h*19.0 + 4.0*t + 1.4*tide + 6.0*p.y);
        float veins = sin(p.x*17.0 + p.y*9.0 - 2.0*t + 1.8*ripples);
        float crest = smoothstep(1.39,1.97,veins+ripples);
        float pool = 1.0-smoothstep(0.26,0.71,h);
        float foam = sin(28.0*p.y+1.5*veins+3.0*t)*sin(18.0*p.x-7.0*p.y+2.0*t);
        float well = 1.0-smoothstep(0.24,1.63,r+0.057*tide+0.070*foam);
        // Blue glow spreads across the water plane, broken up by moving foam.
        vec3 wash = c*vec3(0.42,0.43,0.63) + vec3(0.204,0.506,0.498)*well
                    + (0.071*foam + 0.104*crest)*vec3(0.49,0.82,1.0);
        vec3 body = c*vec3(0.68,0.511,0.55)+vec3(0.080,0.258,0.470)
                    + (0.053*veins+0.037*ripples+0.123*crest)*vec3(0.54,0.94,0.48);
        c = mix(body,wash,pool);
        // Break the pool into caustic arcs and carry their light up the column.
        float glint = smoothstep(1.45,1.98, sin(20.0*r-4.0*t+0.84*veins)+ripples);
        float splash = smoothstep(0.30,0.76,h)*(1.0-smoothstep(0.76,1.36,h));
        c += vec3(0.16,0.20,0.10)*glint*(0.36+0.58*well);
        c += vec3(0.035,0.10,0.054)*splash*(0.7+0.3*ripples);
        float depth_factor = smoothstep(0.0,0.56,well+0.07*foam);
        opacity = mix(0.83+0.16*clamp(c.g,0.0,1.0),0.20+0.72*depth_factor+0.08*crest,pool);
        // A thin wash at the outer shore. The film breaks up ahead of each wave.
        float film = smoothstep(0.015,0.49,well+0.055*foam+0.040*tide);
        float path = smoothstep(0.10,0.59,abs(facing));
        opacity *= mix(0.32+0.68*path,0.20+0.80*film,pool);
        c += (1.0-pool)*vec3(0.012,0.073,0.056)*path;
        // A moving reflection below the column thins into transparent blue at the shore.
        c += pool*vec3(0.05,0.12,0.13)*well*well*(0.80+0.20*ripples);
    } else if (technique == 4) {
        point.y -= 1.766354;
        float pulse = sin(3.0*t - 9.0*length(point));
        float flash = sin(2.0*t + 5.0*p.x - 4.0*p.y)*sin(3.0*t + point.y*7.0);
        float core = smoothstep(0.38,0.90,c.b);
        c += vec3(0.043,0.05,0.079)*(0.62*pulse + 0.38*flash)*core;
        float rays = smoothstep(0.14,0.56,length(p));
        c *= 1.0 - rays*vec3(0.102,0.084,0.04);
        c += vec3(0.053,0.046,0.04)*smoothstep(0.34,0.96,c.g)*(1.0-rays);
        c += vec3(0.012,0.016,0.031)*core*(1.0-smoothstep(0.38,0.78,c.g));
    }
    return c;
}

void fragment() {
    int flags = int(round(UV2.y));
    if (packed_page && (flags & 16) != 0 && !FRONT_FACING) discard;
    if (packed_page && !FRONT_FACING) NORMAL = -NORMAL;
    vec4 texel = packed_page ? page_sample(UV) : texture(art, UV);
    int kind = packed_page || mobile ? 0 : flags & 96;
    // A fallback mobile is an upright sprite, without a facing penalty.
    receiver = mobile || kind == 96 ? 0.0 : (kind != 0 ? 2.0 : 1.0);
    if (kind == 96) {
        texel = texelFetch(art, ivec2(UV * vec2(textureSize(art, 0))), 0);
    } else if (grid_weight > 0.0 && kind != 0) {
        vec2 size = vec2(textureSize(art, 0));
        vec2 px = UV * size;
        // A 2:1 diamond hits the boundary between two source rows. Select
        // the second row consistently, even with half-precision mesh UVs.
        vec2 row = dFdy(px);
        if ((flags & 32) != 0 && dot(row, row) > 2.25) px += row * 0.125;
        texel = mix(texel, texelFetch(art, ivec2(clamp(px, vec2(0.0), size - 1.0)), 0), grid_weight);
    }
    if (mobile_half.w <= 0.0 && texel.a < 0.5) discard;
    // Pixels outside a foliage cutout are transparent black in the art
    // atlas. Keep that black out of the filtered leaf colour.
    if (!packed_page && !mobile && (flags & 16) != 0)
        texel.rgb = min(texel.rgb / texel.a, vec3(1.0));
    // FNA interpolates land texels and mip levels in display space.
    vec3 rgb = packed_page ? texel.rgb : scene_rgb(texel.rgb);
    if (terrain_preview) rgb = scene_rgb(COLOR.rgb);
    int mode = flags & 3;
    vec3 display = display_rgb(rgb);
    float shade = floor(display.r * 32.0);
    float spread = max(display.r, max(display.g, display.b)) - min(display.r, min(display.g, display.b));
    bool neutral = spread <= (packed_page ? 8.01 / 255.0 : 0.0);
    if (mobile) {
        vec3 tint = COLOR.rgb * display;
        int flow_code = (flags & 64) != 0 ? int(round(mobile_flow.w)) : 0;
        int technique = flow_code / 64;
        if (technique == 2) {
            // Match the flame's unmodulated fuel in the ClassicUO flow pass.
            tint = display;
        } else if (mobile_half.w > 0.0) {
            vec3 n = NORMAL * inversesqrt(max(dot(NORMAL, NORMAL), 0.00001));
            float mask = texel.a * mobile_finish.y;
            float nh = clamp(dot(n, mobile_half.xyz), 0.0, 1.0);
            float lobe = pow(nh, max(1.0, mobile_half.w) * 0.5);
            float reflection = lobe * (0.48 + lobe * (0.56 + 0.45 * lobe * lobe));
            vec3 key = 2.0 * mobile_half.z * mobile_half.xyz - vec3(0.0, 0.0, 1.0);
            float curved = 0.84 + 0.30 * smoothstep(-0.45, 0.98, dot(n, key));
            float gloss = COLOR.a * mobile_finish.x;
            float response = mobile_normal_mapped ? smoothstep(0.0, 0.077, gloss) : clamp(gloss * 48.0, 0.0, 1.0);
            tint *= 2.0 * mix(1.0, curved, response);
            if (mobile_normal_mapped) {
                float ndl = dot(n, key);
                float shoulder = smoothstep(0.2, 0.82, ndl) * (1.0 - smoothstep(0.82, 1.0, ndl));
                tint += vec3((shoulder * 0.044 - 0.014) * clamp(mask * 6.0, 0.0, 1.0) * response);
                tint -= 0.32 * response * max(tint - vec3(0.435), vec3(0.0));
                // A broad sky reflection reveals convex shoulders and necks.
                // Keep it off the matte membrane and away from unlit outlines.
                float hide = smoothstep(0.12, 0.38, mask);
                float edge = 1.0 - clamp(abs(n.z), 0.0, 1.0);
                float sky = edge * edge * smoothstep(-0.08, 0.64, ndl);
                reflection += mobile_closeup * (0.22 * reflection + 1.30 * hide * (sqrt(lobe) + sky));
            }
            tint += vec3(gloss * reflection * mask * (1.0 + 3.4 * clamp(1.0 - mask * 1.35, 0.0, 1.0)));
        }
        float opacity = 1.0;
        if (technique != 0) {
            float phase = float(flow_code % 64) * (TAU / 48.0);
            tint = element_flow(technique == 2 ? tint : clamp(tint,0.0,1.0), technique, mobile_flow.xyz, phase, UV.x, NORMAL.z, opacity);
        }
        bool painted = (flags & 32) != 0;
        // MobileMesh.fx resolves painted skin at full precision. Other
        // materials and their hue column share the same five-bit channels.
        tint = clamp(tint, 0.0, 1.0);
        bool animal = (flags & 16) != 0;
        float coverage = clamp(fract(UV2.y) * 4.0, 0.0, 1.0);
#ifdef UOHD_FLOW_ALPHA
        // CPU resolves a single frontmost surface before emitting these pixel quads.
        ALPHA = coverage * opacity;
        coverage = 1.0;
#endif
        tint = animal ? display_rgb(scene_rgb(tint) * pow(coverage, 1.4)) : tint * pow(coverage, 0.875);
        vec3 q = animal ? floor(floor(tint * 255.0 + 0.5) / 8.0) : floor(tint * 31.0 + 0.5);
        if (all(equal(q, vec3(0.0)))) q = animal ? vec3(0.0, 0.0, 1.0) : vec3(1.0);
        shade = painted ? round(dot(tint, vec3(0.2126, 0.7152, 0.0722)) * 31.0) : q.r;
        neutral = q.r == q.g && q.g == q.b;
        vec3 rgb555 = (q * 8.0 + floor(q / 4.0)) / 255.0;
        rgb = scene_rgb(mix(rgb555, tint, painted ? 1.0 : mobile_closeup));
    }
    if (mode == 1 || (mode == 2 && neutral)) {
        int h = int(round(UV2.x)) & 16383;
        rgb = texelFetch(hues, ivec2((h % 16) * 32 + min(31, int(shade)), h / 16), 0).rgb;
    }
    float glow = 0.0;
    if ((flags & 12) != 0 && shaded) {
        // ClassicUO EmissionKey separates warm glass and white flame cores
        // from their unlit supports in the very same mesh.
        vec3 c = display_rgb(rgb);
        float high = max(c.r, max(c.g, c.b));
        float low = min(c.r, min(c.g, c.b));
        float saturation = (high - low) / max(high, 0.0001);
        float warm = step(c.b, c.g) * step(c.g, c.r * 1.2);
        float color_key = warm * smoothstep(0.55, 0.75, high) * smoothstep(0.45, 0.65, saturation);
        float core = smoothstep(0.86, 0.96, low) * step(c.b, c.r);
        glow = (flags & 8) != 0 ? 1.0 : max(color_key, core);
    }
    ALBEDO = shaded ? rgb * (1.0 - glow) : vec3(0.0);
    // ClassicUO multiplies the resolved art by the light buffer in display
    // space. Apply it once, including on already shaded mobile pixels.
    vec3 ambient = !shaded || daylight.x >= 1.0 ? rgb : scene_rgb(display_rgb(rgb) * daylight);
    EMISSION = mix(ambient, mobile ? rgb : rgb * (2.0 - rgb), glow);
    vec4 horizon = texelFetch(light_data, ivec2(2, textureSize(light_data, 0).y - 1), 0);
    if (horizon.a > 0.0) {
        float range = length(scene_point.xz) * horizon.a;
        float haze = smoothstep(0.34, 1.0, range) * (0.46 + 0.54 * smoothstep(0.88, 1.0, range));
        EMISSION = mix(EMISSION, scene_rgb(horizon.rgb), haze);
        ALBEDO *= 1.0 - haze;
    }
    if (OUTPUT_IS_SRGB) {
        reflectance = ALBEDO;
        ALBEDO = vec3(1.0);
        EMISSION = compatibility_emission(EMISSION);
    }
    ROUGHNESS = 1.0;
}

// WorldLighting3D supplies a projected light texture for each source.
// Keep its horizontal falloff all the way from the floor to the flame.
mat3 light_basis(int row) {
    return mat3(texelFetch(light_data, ivec2(0, row), 0).xyz,
                texelFetch(light_data, ivec2(1, row), 0).xyz,
                texelFetch(light_data, ivec2(2, row), 0).xyz);
}

void light() {
    int sky_row = textureSize(light_data, 0).y - 1;
    // Only the two parallel lenses stretch the map. The perspective
    // camera already supplies physical coordinates for both lighting paths.
    bool parallel_view = PROJECTION_MATRIX[3][3] != 0.0;
    mat3 stretch = mat3(1.0);
    if (parallel_view) stretch = light_basis(sky_row - 1);
    vec3 n = normalize(stretch * mat3(INV_VIEW_MATRIX) * NORMAL);
    vec3 gain = vec3(0.0);
    if (LIGHT_IS_DIRECTIONAL) {
        vec3 direction = texelFetch(light_data, ivec2(0, sky_row), 0).xyz;
        vec3 direct = texelFetch(light_data, ivec2(1, sky_row), 0).xyz;
        float cosine = dot(n, direction);
        float facing = receiver == 0.0 ? 0.7 : clamp(cosine, 0.0, 1.0);
        if (receiver == 2.0 && n.y < 0.98) {
            float wrap = max(0.5 - abs(cosine), 0.0);
            facing += 0.5 * wrap * wrap;
        }
        gain = direct * (facing * ATTENUATION);
    } else if (ATTENUATION > 0.0) {
        int row = int(round(LIGHT_COLOR.r / PI));
        vec4 source = texelFetch(light_data, ivec2(0, row), 0);
        vec4 params = texelFetch(light_data, ivec2(2, row), 0);
        vec3 point = scene_point;
        if (parallel_view) point = light_basis(0) * point;
        vec3 delta = point - source.xyz;
        vec3 away = delta;
        away.y -= clamp(delta.y, -source.w, 0.0);
        float dist = length(away);
        if (dist < params.x) {
            vec4 rect = texelFetch(light_data, ivec2(1, row), 0);
            float across = length(away.xz);
            vec2 ground = across > 0.001 ? away.xz * (dist / across) : vec2(0.707107 * dist);
            vec2 offset = 22.0 * vec2(ground.x - ground.y, ground.x + ground.y);
            if (all(lessThan(abs(offset), rect.zw))) {
                vec2 uv = (rect.xy + offset) / vec2(textureSize(light_atlas, 0));
                float reach = textureLod(light_atlas, uv, 0.0).r;
                float cosine = -dot(n, delta) / max(length(delta), 0.0001);
                float facing = receiver == 0.0 ? 1.0 : (receiver == 2.0 && n.y < 0.98
                    ? smoothstep(-0.65, 0.5, cosine) : clamp((cosine + 0.35) / 0.85, 0.0, 1.0));
                float fade = 1.0 - pow(length(stretch * delta) / params.w, 4.0);
                float shadow = min(1.0, ATTENUATION / max(fade * fade, 0.0001));
                float gray = clamp(reach * facing * shadow * params.y, 0.0, 1.0);
                gain = vec3(gray);
                vec4 window_data = texelFetch(light_data, ivec2(3, row), 0);
                float axis = window_data.x;
                if (axis == 3.0) {
                    gain *= min(window_data.yzw, vec3(1.0));
                } else if (axis != 0.0) {
                    float through = (abs(axis) < 1.5 ? delta.x : delta.z) * sign(axis);
                    gain *= through > 0.9 && n.y > 0.1 && delta.y < 0.0
                        ? vec3(1.0, 0.72, 0.42) : vec3(0.0);
                }
                if (params.z > 0.0 && gray > 0.0)
                    gain = textureLod(light_ramps, vec2(gray, (params.z - 0.5) / 63.0), 0.0).rgb;
                if (params.z < 0.0) {
                    int h = int(-params.z);
                    vec3 hue = display_rgb(texelFetch(hues, ivec2((h % 16) * 32 + 22, h / 16), 0).rgb);
                    gain *= hue / max(0.0001, max(hue.r, max(hue.g, hue.b)));
                }
            }
        }
    }

    if (any(greaterThan(gain, vec3(0.0)))) {
        // The light buffer is additive and saturates in display space.
        if (OUTPUT_IS_SRGB) {
            // Compatibility composites shadowed lights in separate passes.
            DIFFUSE_LIGHT += linear_rgb(reflectance * min(gain, vec3(1.0) - daylight));
        } else {
            vec3 art_rgb = display_rgb(ALBEDO);
            vec3 base = scene_rgb(art_rgb * daylight);
            vec3 previous = display_rgb(base + DIFFUSE_LIGHT * ALBEDO);
            vec3 lit = scene_rgb(min(art_rgb, previous + art_rgb * gain));
            DIFFUSE_LIGHT = max(lit - base, vec3(0.0)) / max(ALBEDO, vec3(0.00001));
        }
    }
}
