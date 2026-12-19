//--name = quest_range/world_eye
//--eye_left = black
//--eye_right = black
#include "stereokit.hlsli"

float4 left_right;
float4 left_up;
float4 left_fwd;
float4 right_right;
float4 right_up;
float4 right_fwd;
float4 tan_xy;     // x = fitX, y = fitY, z = skyEnabled (1 or 0), w = sharpen strength (0..1)
float4 sun_dir;    // xyz = normalized sun direction in StereoKit room space
float4 sky_east;   // xyz = Dota +X direction in room space (keeps clouds world-locked on snap turn)
float4 sky_north;  // xyz = Dota +Y direction in room space
float4 texel_size; // x = 1/w, y = 1/h, z = w, w = h

Texture2D    eye_left    : register(t0);
SamplerState eye_left_s  : register(s0);
Texture2D    eye_right   : register(t1);
SamplerState eye_right_s : register(s1);

struct vsIn {
    float4 pos  : SV_Position;
    float3 norm : NORMAL0;
    float2 uv   : TEXCOORD0;
    float4 col  : COLOR0;
};

struct psIn {
    float4 pos     : SV_Position;
    float3 ray     : TEXCOORD0;
    float  eye     : TEXCOORD1;
    uint   view_id : SV_RenderTargetArrayIndex;
};

psIn vs(vsIn input, uint id : SV_InstanceID) {
    psIn o;
    o.view_id = id % sk_view_count;
    // StereoKit SkyMaterial renders a fullscreen clip-space quad at the far plane.
    o.pos = input.pos;
    float4 viewRay = mul(o.pos, sk_proj_inv[o.view_id]);
    float3 viewDir = viewRay.xyz / viewRay.w;
    o.ray = mul(float4(viewDir, 0.0), transpose(sk_view[o.view_id])).xyz;
    o.eye = (float)(o.view_id + sk_eye_offset);
    return o;
}

float hash21(float2 p) {
    p = frac(p * float2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return frac(p.x * p.y);
}

float noise2(float2 p) {
    float2 i = floor(p);
    float2 f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    float a = hash21(i);
    float b = hash21(i + float2(1.0, 0.0));
    float c = hash21(i + float2(0.0, 1.0));
    float d = hash21(i + float2(1.0, 1.0));
    return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
}

float fbm(float2 p) {
    float v = 0.0;
    float a = 0.5;
    for (int k = 0; k < 3; k++) {
        v += a * noise2(p);
        p = p * 2.03 + float2(17.1, 31.7);
        a *= 0.5;
    }
    return v;
}

float3 procedural_sky(float3 dir) {
    float y = dir.y;
    // Rich sunlit daylight sky dome in linear space (StereoKit PrimaryStereo is rgba32_sRGB).
    float3 zenith  = float3(0.055, 0.21, 0.56);
    float3 midsky  = float3(0.16, 0.42, 0.76);
    float3 horizon = float3(0.45, 0.62, 0.74);
    float3 valley  = float3(0.12, 0.20, 0.22);

    float upT = saturate(y);
    float3 sky = lerp(horizon, midsky, smoothstep(0.0, 0.28, upT));
    sky = lerp(sky, zenith, smoothstep(0.22, 0.88, upT));
    // Soft valley mist if viewing slightly below the horizon past the far map edge.
    sky = lerp(valley, sky, smoothstep(-0.18, 0.03, y));

    // Sun disc + warm atmospheric halo.
    float3 sun = normalize(sun_dir.xyz);
    float sDot = max(dot(dir, sun), 0.0);
    sky += float3(1.0, 0.84, 0.58) * (pow(sDot, 8.0) * 0.22 + pow(sDot, 160.0) * 1.4);

    // High-altitude wispy clouds mapped onto a gentle dome (world-locked via sky_east/sky_north).
    if (y > 0.01) {
        float2 compass = float2(dot(dir, sky_east.xyz), dot(dir, sky_north.xyz));
        float2 uv = compass / (y + 0.22) * 1.35 + float2(sk_time * 0.004, sk_time * 0.002);
        float c = fbm(uv);
        float cover = smoothstep(0.47, 0.76, c) * smoothstep(0.015, 0.26, y) * (1.0 - smoothstep(0.82, 1.0, y) * 0.25);
        float3 cloudLit = lerp(float3(0.56, 0.68, 0.82), float3(1.0, 0.96, 0.88), 0.55 + 0.45 * pow(sDot, 2.0));
        sky = lerp(sky, cloudLit, cover * 0.62);
    }
    return sky;
}

float4 sample_eye(bool isRight, float2 uv) {
    return isRight
        ? eye_right.Sample(eye_right_s, saturate(uv))
        : eye_left.Sample(eye_left_s, saturate(uv));
}

static const float kBorderAlpha = 0.06;

// Fast 5-tap Catmull-Rom bicubic upscale + true 1-texel AMD FidelityFX CAS.
// Keeps tree foliage, bark, and terrain crisp at 2576x2696 VR output with zero dark halos or coarse ringing.
float4 sample_upscale_cas(bool isRight, float2 uv, float sharpStrength) {
    float2 size = texel_size.zw;
    float2 inv  = texel_size.xy;
    float4 base;
    if (size.x < 2.0 || size.y < 2.0) {
        base = sample_eye(isRight, uv);
    } else {
        // 5-tap Catmull-Rom bicubic
        float2 samplePos = uv * size;
        float2 texPos1   = floor(samplePos - 0.5) + 0.5;
        float2 f         = samplePos - texPos1;
        float2 w0 = f * (-0.5 + f * (1.0 - 0.5 * f));
        float2 w1 = 1.0 + f * f * (-2.5 + 1.5 * f);
        float2 w2 = f * (0.5 + f * (2.0 - 1.5 * f));
        float2 w3 = f * f * (-0.5 + 0.5 * f);

        float2 w12      = w1 + w2;
        float2 offset12 = w2 / max(w12, 1e-4);

        float2 tc0  = (texPos1 - 1.0) * inv;
        float2 tc3  = (texPos1 + 2.0) * inv;
        float2 tc12 = (texPos1 + offset12) * inv;

        float4 sTop   = sample_eye(isRight, float2(tc12.x, tc0.y));
        float4 sLeft  = sample_eye(isRight, float2(tc0.x,  tc12.y));
        float4 sMid   = sample_eye(isRight, float2(tc12.x, tc12.y));
        float4 sRight = sample_eye(isRight, float2(tc3.x,  tc12.y));
        float4 sBot   = sample_eye(isRight, float2(tc12.x, tc3.y));

        float wTop   = w12.x * w0.y;
        float wLeft  = w0.x  * w12.y;
        float wMid   = w12.x * w12.y;
        float wRight = w3.x  * w12.y;
        float wBot   = w12.x * w3.y;
        float wSum   = wTop + wLeft + wMid + wRight + wBot;

        float4 bicubic = (sTop * wTop + sLeft * wLeft + sMid * wMid + sRight * wRight + sBot * wBot) / max(wSum, 1e-4);
        // Clamp against neighborhood bounds to eliminate Catmull-Rom halo ringing on high-contrast silhouettes.
        float4 minN = min(sMid, min(min(sTop, sBot), min(sLeft, sRight)));
        float4 maxN = max(sMid, max(max(sTop, sBot), max(sLeft, sRight)));
        base = clamp(bicubic, minN, maxN);

        float worldCov = saturate((base.a - kBorderAlpha) / (1.0 - kBorderAlpha));
        if (sharpStrength > 0.001 && worldCov > 0.25) {
            // True symmetric +/-1 texel cross taps (L1-resident inside the 4x4 bicubic footprint).
            // Works cleanly right up to tree leaf edges because 1px sky borders carry dilated foreground RGB (alpha >= 0.06).
            float4 cn = sample_eye(isRight, uv + float2(0.0, -inv.y));
            float4 cs = sample_eye(isRight, uv + float2(0.0,  inv.y));
            float4 cw = sample_eye(isRight, uv + float2(-inv.x, 0.0));
            float4 ce = sample_eye(isRight, uv + float2( inv.x, 0.0));
            float minA = min(min(cn.a, cs.a), min(cw.a, ce.a));
            float valid = smoothstep(0.03, 0.055, minA) * smoothstep(0.25, 0.70, worldCov);

            float3 c  = base.rgb;
            float3 mn = min(c, min(min(cn.rgb, cs.rgb), min(cw.rgb, ce.rgb)));
            float3 mx = max(c, max(max(cn.rgb, cs.rgb), max(cw.rgb, ce.rgb)));
            float3 amp = saturate(min(mn, 1.0 - mx) / max(mx, 1e-4));
            float3 weight = sqrt(amp) * (-0.155 * sharpStrength);
            float3 sharpened = (c + (cn.rgb + cs.rgb + cw.rgb + ce.rgb) * weight) / max(1.0 + 4.0 * weight, 1e-4);
            base.rgb = saturate(lerp(c, sharpened, valid));
        }
    }
    return base;
}

float3 vr_color_polish(float3 rgb) {
    // Restrained vibrance boost for Quest 2 LCD panels without crushing shadows or shifting hues.
    float l = dot(rgb, float3(0.2126, 0.7152, 0.0722));
    float maxC = max(rgb.r, max(rgb.g, rgb.b));
    float minC = min(rgb.r, min(rgb.g, rgb.b));
    float sat = maxC - minC;
    // Boost muted colors gently, leave already-vivid spells/effects natural.
    float boost = 0.09 * (1.0 - saturate(sat * 1.4));
    return saturate(lerp(float3(l, l, l), rgb, 1.0 + boost));
}

float4 ps(psIn input) : SV_TARGET {
    float3 dir = normalize(input.ray);
    bool isRight = input.eye > 0.5;
    float3 rAxis = isRight ? right_right.xyz : left_right.xyz;
    float3 uAxis = isRight ? right_up.xyz    : left_up.xyz;
    float3 fAxis = isRight ? right_fwd.xyz   : left_fwd.xyz;

    float cx = dot(dir, rAxis);
    float cy = dot(dir, uAxis);
    float cz = dot(dir, fAxis);

    float2 uv = float2(
        0.5 + 0.5 * (cx / max(cz, 0.0001)) / tan_xy.x,
        0.5 - 0.5 * (cy / max(cz, 0.0001)) / tan_xy.y
    );

    float inBounds = (cz > 0.001 && uv.x >= 0.0 && uv.x <= 1.0 && uv.y >= 0.0 && uv.y <= 1.0) ? 1.0 : 0.0;
    float4 dota = sample_upscale_cas(isRight, uv, tan_xy.w);

    if (tan_xy.z < 0.5) {
        return float4(dota.rgb * inBounds, 1.0);
    }

    float3 sky = procedural_sky(dir);
    float3 worldRgb = vr_color_polish(dota.rgb);
    float worldMask = inBounds * saturate((dota.a - kBorderAlpha) / (1.0 - kBorderAlpha));
    // Preserve bright spells, tower beams and sparks over deep sky (alpha == 0) while preventing dilated
    // tree-border colors (alpha >= kBorderAlpha) from adding a green halo onto the sky.
    float isDeepSky = (1.0 - smoothstep(0.004, 0.025, dota.a)) * inBounds;
    float peak = max(dota.r, max(dota.g, dota.b));
    float particleGlow = smoothstep(0.10, 0.32, peak) * isDeepSky;
    float3 skyBg = sky + dota.rgb * particleGlow;
    return float4(lerp(skyBg, worldRgb, worldMask), 1.0);
}
