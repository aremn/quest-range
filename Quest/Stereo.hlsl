#include <stereokit.hlsli>
//--name = QuestRange/Stereo
//--leftEye = black
//--rightEye = black
//--lens = 1, 1, 0, 0
Texture2D leftEye : register(t0);
Texture2D rightEye : register(t1);
SamplerState eyeSampler : register(s0);
float4 lens;

struct Vertex {
    float4 pos : SV_POSITION;
    float2 uv : TEXCOORD0;
    nointerpolation uint eye : TEXCOORD1;
    uint slice : SV_RenderTargetArrayIndex;
};

Vertex vs(float2 uv : TEXCOORD0, uint id : SV_InstanceID) {
    Vertex o;
    o.slice = id % sk_view_count;
    o.eye = o.slice + sk_eye_offset;
    o.pos = float4(uv * float2(2,-2) + float2(-1,1), 0.99999, 1);
    // Unproject asymmetric per-eye frusta. Dota uses a symmetric perspective.
    float4 ray = mul(float4(o.pos.xy, 0.5, 1), sk_proj_inv[o.slice]);
    o.uv = 0.5 + ray.xy * float2(lens.x, -lens.y) / -ray.z;
    return o;
}

float4 ps(Vertex input) : SV_TARGET {
    if (any(input.uv < 0) || any(input.uv > 1) || (input.uv.y < .012 && input.uv.x < .19)) discard;
    return input.eye == 0 ? leftEye.Sample(eyeSampler, input.uv) : rightEye.Sample(eyeSampler, input.uv);
}
