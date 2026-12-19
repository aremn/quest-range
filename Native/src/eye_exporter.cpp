#include "eye_exporter.hpp"
#include "log.hpp"

#include <windows.h>
#include <d3dcompiler.h>
#include <dxgi1_2.h>
#include <atomic>
#include <cstring>

namespace qr {
namespace {

bool IsRgba8(DXGI_FORMAT format) {
    return format == DXGI_FORMAT_R8G8B8A8_UNORM || format == DXGI_FORMAT_R8G8B8A8_TYPELESS
        || format == DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
}

DXGI_FORMAT DepthSrvFormat(DXGI_FORMAT format) {
    switch (format) {
        case DXGI_FORMAT_R24G8_TYPELESS:
        case DXGI_FORMAT_D24_UNORM_S8_UINT:
            return DXGI_FORMAT_R24_UNORM_X8_TYPELESS;
        case DXGI_FORMAT_R32G8X24_TYPELESS:
        case DXGI_FORMAT_D32_FLOAT_S8X24_UINT:
            return DXGI_FORMAT_R32_FLOAT_X8X24_TYPELESS;
        case DXGI_FORMAT_R32_TYPELESS:
        case DXGI_FORMAT_D32_FLOAT:
            return DXGI_FORMAT_R32_FLOAT;
        default:
            return DXGI_FORMAT_UNKNOWN;
    }
}

// Single-pass D3D11 Compute Shader:
// 1) Depth-aware NVIDIA FXAA 3.11 (never bleeds black sky void into tree leaves; crisp subpixel blend for foliage).
// 2) Foreground color dilation into the 1px sky border (alpha sentinel 0.06 -> worldMask 0.0) + non-eroding
//    morphological staircase-corner AA so thin 1px pine needles stay solid with zero black or glowing halos.
const char kDepthMaskCs[] = R"HLSL(
Texture2D<float4> srcColor : register(t0);
Texture2D<float>  srcDepth : register(t1);
SamplerState      linClamp : register(s0);
RWTexture2D<unorm float4> dstOut : register(u0);

static const float kBorderAlpha = 0.06;

float luma(float3 c) {
    return dot(c, float3(0.299, 0.587, 0.114));
}

float depthMaskAt(int2 p, int2 maxCoord) {
    float d = srcDepth.Load(int3(clamp(p, int2(0, 0), maxCoord), 0));
    float nearZero = smoothstep(0.00010, 0.00048, d);
    float nearOne  = smoothstep(0.00010, 0.00048, 1.0 - d);
    return nearZero * nearOne;
}

float3 loadColor(int2 p, int2 maxCoord) {
    return srcColor.Load(int3(clamp(p, int2(0, 0), maxCoord), 0)).rgb;
}

[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID) {
    uint w, h;
    dstOut.GetDimensions(w, h);
    if (id.x >= w || id.y >= h) return;

    int2 ip = int2(id.xy);
    int2 maxCoord = int2(w - 1, h - 1);
    float2 frameSize = float2((float)w, (float)h);
    float2 rcpFrame = float2(1.0 / (float)w, 1.0 / (float)h);
    float2 uv = (float2(ip) + 0.5) * rcpFrame;

    // --- 1. Hardware-depth 3x3 neighborhood ---
    float aC  = depthMaskAt(ip, maxCoord);
    float aN  = depthMaskAt(ip + int2( 0, -1), maxCoord);
    float aS  = depthMaskAt(ip + int2( 0,  1), maxCoord);
    float aW  = depthMaskAt(ip + int2(-1,  0), maxCoord);
    float aE  = depthMaskAt(ip + int2( 1,  0), maxCoord);
    float aNW = depthMaskAt(ip + int2(-1, -1), maxCoord);
    float aNE = depthMaskAt(ip + int2( 1, -1), maxCoord);
    float aSW = depthMaskAt(ip + int2(-1,  1), maxCoord);
    float aSE = depthMaskAt(ip + int2( 1,  1), maxCoord);

    float aMin4 = min(aC, min(min(aN, aS), min(aW, aE)));
    float aMin8 = min(aMin4, min(min(aNW, aNE), min(aSW, aSE)));
    float aMax8 = max(aC, max(max(max(aN, aS), max(aW, aE)), max(max(aNW, aNE), max(aSW, aSE))));

    float3 rgbM = loadColor(ip, maxCoord);

    // Case A: Deep sky (no solid world in 3x3). Keep raw color + alpha=0 so bright spells over sky glow untouched.
    if (aC < 0.05 && aMax8 < 0.5) {
        dstOut[id.xy] = float4(rgbM, 0.0);
        return;
    }

    float3 rgbN  = loadColor(ip + int2( 0, -1), maxCoord);
    float3 rgbS  = loadColor(ip + int2( 0,  1), maxCoord);
    float3 rgbW  = loadColor(ip + int2(-1,  0), maxCoord);
    float3 rgbE  = loadColor(ip + int2( 1,  0), maxCoord);
    float3 rgbNW = loadColor(ip + int2(-1, -1), maxCoord);
    float3 rgbNE = loadColor(ip + int2( 1, -1), maxCoord);
    float3 rgbSW = loadColor(ip + int2(-1,  1), maxCoord);
    float3 rgbSE = loadColor(ip + int2( 1,  1), maxCoord);

    // Case B: 1px sky border next to world geometry (especially tree foliage).
    // Dilate neighboring solid world RGB into the border pixel so bilinear/Catmull-Rom never blends black void
    // into leaves, and apply gentle morphological coverage only on diagonal staircase notches.
    if (aC < 0.05) {
        float peakM = max(rgbM.r, max(rgbM.g, rgbM.b));
        if (peakM > 0.45) {
            dstOut[id.xy] = float4(rgbM, 0.0);
            return;
        }
        float3 sumRgb = 0.0;
        float  sumW   = 0.0;
        if (aN  >= 0.5) { sumRgb += rgbN  * 2.0; sumW += 2.0; }
        if (aS  >= 0.5) { sumRgb += rgbS  * 2.0; sumW += 2.0; }
        if (aW  >= 0.5) { sumRgb += rgbW  * 2.0; sumW += 2.0; }
        if (aE  >= 0.5) { sumRgb += rgbE  * 2.0; sumW += 2.0; }
        if (aNW >= 0.5) { sumRgb += rgbNW;       sumW += 1.0; }
        if (aNE >= 0.5) { sumRgb += rgbNE;       sumW += 1.0; }
        if (aSW >= 0.5) { sumRgb += rgbSW;       sumW += 1.0; }
        if (aSE >= 0.5) { sumRgb += rgbSE;       sumW += 1.0; }
        float3 dilatedRgb = (sumW > 0.0) ? (sumRgb / sumW) : rgbM;

        float corner = max(max(aN * aW, aN * aE), max(aS * aW, aS * aE));
        float cardCount = aN + aS + aW + aE;
        float notchCov = (corner > 0.5) ? saturate(0.18 + 0.16 * max(cardCount - 2.0, 0.0)) : 0.0;
        float borderAlpha = kBorderAlpha + notchCov * (1.0 - kBorderAlpha);
        dstOut[id.xy] = float4(dilatedRgb, borderAlpha);
        return;
    }

    // --- 2. Case C: Solid world pixel — Depth-safe FXAA 3.11 (strictly never samples black sky void) ---
    float3 aaRgb = rgbM;
    if (aMin8 > 0.5) {
        float lumaM = luma(rgbM);
        float lumaN = luma(rgbN);
        float lumaS = luma(rgbS);
        float lumaW = luma(rgbW);
        float lumaE = luma(rgbE);

        float rangeMin = min(lumaM, min(min(lumaN, lumaS), min(lumaW, lumaE)));
        float rangeMax = max(lumaM, max(max(lumaN, lumaS), max(lumaW, lumaE)));
        float range = rangeMax - rangeMin;

        if (range >= max(0.0312, rangeMax * 0.125)) {
            float lumaNW = luma(rgbNW);
            float lumaNE = luma(rgbNE);
            float lumaSW = luma(rgbSW);
            float lumaSE = luma(rgbSE);

            float lumaNS = lumaN + lumaS;
            float lumaWE = lumaW + lumaE;
            float lumaCornersW = lumaNW + lumaSW;
            float lumaCornersE = lumaNE + lumaSE;
            float lumaCornersN = lumaNW + lumaNE;
            float lumaCornersS = lumaSW + lumaSE;

            float edgeHorz = abs(-2.0 * lumaW + lumaCornersW) + abs(-2.0 * lumaM + lumaNS) * 2.0 + abs(-2.0 * lumaE + lumaCornersE);
            float edgeVert = abs(-2.0 * lumaN + lumaCornersN) + abs(-2.0 * lumaM + lumaWE) * 2.0 + abs(-2.0 * lumaS + lumaCornersS);
            bool horzSpan = edgeHorz >= edgeVert;

            // Crisp VR subpixel cap (0.42 vs default 0.75): smooths staircasing without mushing tree bark & leaves.
            float subpixLuma = (2.0 * (lumaNS + lumaWE) + (lumaCornersN + lumaCornersS)) * (1.0 / 12.0);
            float subpixC = saturate(abs(subpixLuma - lumaM) / range);
            float subpixD = (-2.0 * subpixC + 3.0) * subpixC * subpixC;
            float subpixBlend = subpixD * subpixD * 0.42;

            float luma1 = horzSpan ? lumaN : lumaW;
            float luma2 = horzSpan ? lumaS : lumaE;
            float grad1 = abs(luma1 - lumaM);
            float grad2 = abs(luma2 - lumaM);
            bool is1Steepest = grad1 >= grad2;
            float gradScaled = 0.25 * max(grad1, grad2);

            float stepLen = horzSpan ? rcpFrame.y : rcpFrame.x;
            float lumaLocalAvg;
            if (is1Steepest) {
                stepLen = -stepLen;
                lumaLocalAvg = 0.5 * (luma1 + lumaM);
            } else {
                lumaLocalAvg = 0.5 * (luma2 + lumaM);
            }

            float2 curUv = uv;
            if (horzSpan) curUv.y += stepLen * 0.5;
            else          curUv.x += stepLen * 0.5;

            float2 offset = horzSpan ? float2(rcpFrame.x, 0.0) : float2(0.0, rcpFrame.y);
            float2 uv1 = curUv - offset;
            float2 uv2 = curUv + offset;

            float lumaEnd1 = luma(srcColor.SampleLevel(linClamp, uv1, 0).rgb) - lumaLocalAvg;
            float lumaEnd2 = luma(srcColor.SampleLevel(linClamp, uv2, 0).rgb) - lumaLocalAvg;
            bool reached1 = abs(lumaEnd1) >= gradScaled;
            bool reached2 = abs(lumaEnd2) >= gradScaled;
            bool reachedBoth = reached1 && reached2;

            static const float kSteps[6] = { 1.0, 1.5, 2.0, 2.0, 4.0, 8.0 };
            [unroll]
            for (int s = 0; s < 6; s++) {
                if (reachedBoth) break;
                if (!reached1) {
                    uv1 -= offset * kSteps[s];
                    lumaEnd1 = luma(srcColor.SampleLevel(linClamp, uv1, 0).rgb) - lumaLocalAvg;
                    reached1 = abs(lumaEnd1) >= gradScaled;
                }
                if (!reached2) {
                    uv2 += offset * kSteps[s];
                    lumaEnd2 = luma(srcColor.SampleLevel(linClamp, uv2, 0).rgb) - lumaLocalAvg;
                    reached2 = abs(lumaEnd2) >= gradScaled;
                }
                reachedBoth = reached1 && reached2;
            }

            float dist1 = horzSpan ? (uv.x - uv1.x) : (uv.y - uv1.y);
            float dist2 = horzSpan ? (uv2.x - uv.x) : (uv2.y - uv.y);
            bool isDir1 = dist1 < dist2;
            float distMin = min(dist1, dist2);
            float spanLen = max(dist1 + dist2, 1e-5);
            float pixelOffset = -distMin / spanLen + 0.5;

            bool lumaMSmaller = lumaM < lumaLocalAvg;
            bool goodSpan = ((isDir1 ? lumaEnd1 : lumaEnd2) < 0.0) != lumaMSmaller;
            float finalOffset = max(goodSpan ? pixelOffset : 0.0, subpixBlend);

            float2 finalUv = uv;
            if (horzSpan) finalUv.y += finalOffset * stepLen;
            else          finalUv.x += finalOffset * stepLen;

            int2 targetIp = int2(clamp(floor(finalUv * frameSize), float2(0.0, 0.0), float2(maxCoord)));
            if (depthMaskAt(targetIp, maxCoord) > 0.5) {
                aaRgb = srcColor.SampleLevel(linClamp, finalUv, 0).rgb;
            }
        }
    }

    // --- 3. Non-eroding silhouette coverage (preserves thin 1px pine needles at 1.0, softens 45-deg tips) ---
    float cov = aC;
    bool isThin = (aN + aS < 0.5) || (aW + aE < 0.5);
    if (!isThin && aC > 0.95 && aMin4 < 0.5) {
        float skyCorner = max(max((1.0 - aN) * (1.0 - aW), (1.0 - aN) * (1.0 - aE)),
                              max((1.0 - aS) * (1.0 - aW), (1.0 - aS) * (1.0 - aE)));
        if (skyCorner > 0.5) {
            cov = 0.82;
        }
    }
    float outAlpha = kBorderAlpha + cov * (1.0 - kBorderAlpha);
    dstOut[id.xy] = float4(aaRgb, outAlpha);
}
)HLSL";

// Moves a handle into the target process and returns its value there, or 0.
uint64_t GiveTo(HANDLE process, HANDLE local) {
    HANDLE remote = nullptr;
    BOOL ok = DuplicateHandle(GetCurrentProcess(), local, process, &remote, 0, FALSE,
        DUPLICATE_SAME_ACCESS | DUPLICATE_CLOSE_SOURCE);
    return ok ? reinterpret_cast<uint64_t>(remote) : 0;
}

} // namespace

void EyeExporter::ReleaseMask() {
    if (maskSampler_) { maskSampler_->Release(); maskSampler_ = nullptr; }
    if (maskOutUav_) { maskOutUav_->Release(); maskOutUav_ = nullptr; }
    if (maskOut_) { maskOut_->Release(); maskOut_ = nullptr; }
    if (maskDepthSrv_) { maskDepthSrv_->Release(); maskDepthSrv_ = nullptr; }
    if (maskDepth_) { maskDepth_->Release(); maskDepth_ = nullptr; }
    if (maskColorSrv_) { maskColorSrv_->Release(); maskColorSrv_ = nullptr; }
    if (maskColor_) { maskColor_->Release(); maskColor_ = nullptr; }
    if (maskCs_) { maskCs_->Release(); maskCs_ = nullptr; }
    maskDepthFmt_ = DXGI_FORMAT_UNKNOWN;
    maskDisabled_ = false;
}

void EyeExporter::Release() {
    ReleaseMask();
    for (auto*& texture : textures_) {
        if (texture) texture->Release();
        texture = nullptr;
    }
    if (fence_) fence_->Release();
    fence_ = nullptr;
    width_ = height_ = sharedPid_ = 0;
    slot_ = newest_ = -1;
}

bool EyeExporter::PrepareMask(ID3D11Device* device, DXGI_FORMAT colorFmt, DXGI_FORMAT depthFmt) {
    if (maskDisabled_) return false;
    if (maskCs_ && maskDepthFmt_ == depthFmt) return true;
    ReleaseMask();
    DXGI_FORMAT depthSrvFmt = DepthSrvFormat(depthFmt);
    if (depthSrvFmt == DXGI_FORMAT_UNKNOWN) {
        Logf("[Eyes] Unsupported depth format %u for sky mask, falling back to raw copy", static_cast<unsigned>(depthFmt));
        maskDisabled_ = true;
        return false;
    }

    ID3DBlob* bytecode = nullptr;
    ID3DBlob* errors = nullptr;
    HRESULT hr = D3DCompile(kDepthMaskCs, std::strlen(kDepthMaskCs), "qr_depth_mask.hlsl",
        nullptr, nullptr, "main", "cs_5_0", D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, &bytecode, &errors);
    if (FAILED(hr) || !bytecode) {
        Logf("[Eyes] FXAA + depth mask CS compile failed: 0x%08lx (%s)",
            static_cast<unsigned long>(hr),
            errors ? static_cast<const char*>(errors->GetBufferPointer()) : "no details");
        if (errors) errors->Release();
        if (bytecode) bytecode->Release();
        maskDisabled_ = true;
        return false;
    }
    if (errors) errors->Release();

    hr = device->CreateComputeShader(bytecode->GetBufferPointer(), bytecode->GetBufferSize(), nullptr, &maskCs_);
    bytecode->Release();

    D3D11_SAMPLER_DESC samp{};
    samp.Filter = D3D11_FILTER_MIN_MAG_MIP_LINEAR;
    samp.AddressU = samp.AddressV = samp.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
    samp.MaxLOD = D3D11_FLOAT32_MAX;
    if (SUCCEEDED(hr)) hr = device->CreateSamplerState(&samp, &maskSampler_);

    D3D11_TEXTURE2D_DESC cDesc{};
    cDesc.Width = width_;
    cDesc.Height = height_;
    cDesc.MipLevels = cDesc.ArraySize = cDesc.SampleDesc.Count = 1;
    cDesc.Format = (colorFmt == DXGI_FORMAT_R8G8B8A8_TYPELESS) ? DXGI_FORMAT_R8G8B8A8_TYPELESS : DXGI_FORMAT_R8G8B8A8_UNORM;
    cDesc.BindFlags = D3D11_BIND_SHADER_RESOURCE;
    if (SUCCEEDED(hr)) hr = device->CreateTexture2D(&cDesc, nullptr, &maskColor_);
    if (SUCCEEDED(hr)) {
        D3D11_SHADER_RESOURCE_VIEW_DESC srv{};
        srv.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        srv.ViewDimension = D3D11_SRV_DIMENSION_TEXTURE2D;
        srv.Texture2D.MipLevels = 1;
        hr = device->CreateShaderResourceView(maskColor_, &srv, &maskColorSrv_);
    }

    D3D11_TEXTURE2D_DESC dDesc{};
    dDesc.Width = width_;
    dDesc.Height = height_;
    dDesc.MipLevels = dDesc.ArraySize = dDesc.SampleDesc.Count = 1;
    dDesc.Format = depthFmt;
    dDesc.BindFlags = D3D11_BIND_SHADER_RESOURCE;
    if (SUCCEEDED(hr)) hr = device->CreateTexture2D(&dDesc, nullptr, &maskDepth_);
    if (SUCCEEDED(hr)) {
        D3D11_SHADER_RESOURCE_VIEW_DESC srv{};
        srv.Format = depthSrvFmt;
        srv.ViewDimension = D3D11_SRV_DIMENSION_TEXTURE2D;
        srv.Texture2D.MipLevels = 1;
        hr = device->CreateShaderResourceView(maskDepth_, &srv, &maskDepthSrv_);
    }

    D3D11_TEXTURE2D_DESC oDesc{};
    oDesc.Width = width_;
    oDesc.Height = height_;
    oDesc.MipLevels = oDesc.ArraySize = oDesc.SampleDesc.Count = 1;
    oDesc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    oDesc.BindFlags = D3D11_BIND_UNORDERED_ACCESS;
    if (SUCCEEDED(hr)) hr = device->CreateTexture2D(&oDesc, nullptr, &maskOut_);
    if (SUCCEEDED(hr)) {
        D3D11_UNORDERED_ACCESS_VIEW_DESC uav{};
        uav.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        uav.ViewDimension = D3D11_UAV_DIMENSION_TEXTURE2D;
        hr = device->CreateUnorderedAccessView(maskOut_, &uav, &maskOutUav_);
    }

    if (FAILED(hr)) {
        Logf("[Eyes] FXAA + depth mask pipeline init failed: 0x%08lx -> falling back to raw copy", static_cast<unsigned long>(hr));
        ReleaseMask();
        maskDisabled_ = true;
        return false;
    }
    maskDepthFmt_ = depthFmt;
    Logf("[Eyes] FXAA 3.11 + Depth sky-mask CS ready (%ux%u depthFmt=%u -> srvFmt=%u)",
        width_, height_, static_cast<unsigned>(depthFmt), static_cast<unsigned>(depthSrvFmt));
    return true;
}

bool EyeExporter::Prepare(ID3D11Texture2D* src, PoseRingBuffer* ring) {
    D3D11_TEXTURE2D_DESC desc{};
    src->GetDesc(&desc);
    if (desc.Width != width_ || desc.Height != height_) {
        Release();
        if (!IsRgba8(desc.Format) || desc.SampleDesc.Count != 1) {
            Logf("[Eyes] Unsupported eye texture fmt=%u msaa=%u", static_cast<unsigned>(desc.Format), desc.SampleDesc.Count);
            return false;
        }
        ID3D11Device* device = nullptr;
        ID3D11Device5* device5 = nullptr;
        src->GetDevice(&device);
        HRESULT hr = device->QueryInterface(__uuidof(ID3D11Device5), reinterpret_cast<void**>(&device5));
        if (SUCCEEDED(hr)) {
            hr = device5->CreateFence(value_, D3D11_FENCE_FLAG_SHARED, __uuidof(ID3D11Fence), reinterpret_cast<void**>(&fence_));
            device5->Release();
        }
        D3D11_TEXTURE2D_DESC shared{};
        shared.Width = desc.Width;
        shared.Height = desc.Height;
        shared.MipLevels = 1;
        shared.ArraySize = 2;
        shared.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        shared.SampleDesc.Count = 1;
        shared.BindFlags = D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_RENDER_TARGET;
        shared.MiscFlags = D3D11_RESOURCE_MISC_SHARED | D3D11_RESOURCE_MISC_SHARED_NTHANDLE;
        for (auto*& texture : textures_) {
            if (SUCCEEDED(hr)) hr = device->CreateTexture2D(&shared, nullptr, &texture);
        }
        device->Release();
        if (FAILED(hr)) {
            Logf("[Eyes] Could not create shared textures: 0x%08lx", static_cast<unsigned long>(hr));
            return false;
        }
        width_ = desc.Width;
        height_ = desc.Height;
    }
    return sharedPid_ == ring->producerPid || ShareWith(ring);
}

bool EyeExporter::ShareWith(PoseRingBuffer* ring) {
    const uint32_t pid = ring->producerPid;
    HANDLE process = OpenProcess(PROCESS_DUP_HANDLE, FALSE, pid);
    if (!process) {
        Logf("[Eyes] Could not open Quest.exe pid=%u: %lu", pid, GetLastError());
        return false;
    }
    EyeExport& out = ring->eyes;
    for (auto& slot : out.slots) slot.frameId = 0;
    slot_ = newest_ = -1;

    HANDLE local = nullptr;
    bool ok = SUCCEEDED(fence_->CreateSharedHandle(nullptr, GENERIC_ALL, nullptr, &local));
    if (ok) ok = (out.fence = GiveTo(process, local)) != 0;
    for (uint32_t i = 0; ok && i < kEyePairSlots; ++i) {
        IDXGIResource1* resource = nullptr;
        ok = SUCCEEDED(textures_[i]->QueryInterface(__uuidof(IDXGIResource1), reinterpret_cast<void**>(&resource)));
        if (!ok) break;
        ok = SUCCEEDED(resource->CreateSharedHandle(nullptr, DXGI_SHARED_RESOURCE_READ | DXGI_SHARED_RESOURCE_WRITE, nullptr, &local))
            && (out.textures[i] = GiveTo(process, local)) != 0;
        resource->Release();
    }
    CloseHandle(process);
    if (!ok) {
        Logf("[Eyes] Could not share textures with pid=%u", pid);
        return false;
    }
    out.width = width_;
    out.height = height_;
    out.consumerPid = pid;
    std::atomic_thread_fence(std::memory_order_seq_cst);
    out.generation = out.generation + 1;
    sharedPid_ = pid;
    Logf("[Eyes] Sharing %ux%u pairs with pid=%u", width_, height_, pid);
    return true;
}

// The oldest slot that is neither the newest pair nor the one Quest.exe copies from.
int EyeExporter::PickSlot(PoseRingBuffer* ring) {
    EyeExport& out = ring->eyes;
    bool busy[kEyePairSlots] = {};
    while (true) {
        int best = -1;
        for (int i = 0; i < static_cast<int>(kEyePairSlots); ++i) {
            if (busy[i] || i == newest_ || i == out.reading) continue;
            if (best < 0 || out.slots[i].fenceValue < out.slots[best].fenceValue) best = i;
        }
        if (best < 0) return -1;
        // Quest.exe marks a slot, then checks its frameId again. One of the two sides always sees the other.
        out.slots[best].frameId = 0;
        std::atomic_thread_fence(std::memory_order_seq_cst);
        if (out.reading != best) return best;
        busy[best] = true;
    }
}

bool EyeExporter::CopyEye(ID3D11DeviceContext* ctx, ID3D11Texture2D* src, ID3D11Texture2D* depth, int eye, PoseRingBuffer* ring) {
    if (failed_ || !ctx || !src || !ring) return false;
    if (eye == 0) {
        if (!Prepare(src, ring)) {
            failed_ = true; // Logged once. Quest.exe reports that no pairs arrive.
            return false;
        }
        slot_ = PickSlot(ring);
    }
    if (slot_ < 0) return false;

    ID3D11Texture2D* sourceForCopy = src;
    if (depth && !maskDisabled_) {
        D3D11_TEXTURE2D_DESC cDesc{}, dDesc{};
        src->GetDesc(&cDesc);
        depth->GetDesc(&dDesc);
        if (dDesc.Width == width_ && dDesc.Height == height_ && dDesc.SampleDesc.Count == 1) {
            ID3D11Device* device = nullptr;
            src->GetDevice(&device);
            bool ready = device && PrepareMask(device, cDesc.Format, dDesc.Format);
            if (device) device->Release();
            if (ready) {
                ctx->CopyResource(maskColor_, src);
                ctx->CopyResource(maskDepth_, depth);

                ID3D11ComputeShader* prevCs = nullptr;
                ID3D11ShaderResourceView* prevSrvs[2] = {};
                ID3D11SamplerState* prevSamps[1] = {};
                ID3D11UnorderedAccessView* prevUavs[1] = {};
                ctx->CSGetShader(&prevCs, nullptr, nullptr);
                ctx->CSGetShaderResources(0, 2, prevSrvs);
                ctx->CSGetSamplers(0, 1, prevSamps);
                ctx->CSGetUnorderedAccessViews(0, 1, prevUavs);

                ID3D11ShaderResourceView* srvs[2] = {maskColorSrv_, maskDepthSrv_};
                ID3D11SamplerState* samps[1] = {maskSampler_};
                ID3D11UnorderedAccessView* uavs[1] = {maskOutUav_};
                ctx->CSSetShader(maskCs_, nullptr, 0);
                ctx->CSSetShaderResources(0, 2, srvs);
                ctx->CSSetSamplers(0, 1, samps);
                ctx->CSSetUnorderedAccessViews(0, 1, uavs, nullptr);
                ctx->Dispatch((width_ + 7) / 8, (height_ + 7) / 8, 1);

                ID3D11ShaderResourceView* nullSrvs[2] = {};
                ID3D11UnorderedAccessView* nullUavs[1] = {};
                ctx->CSSetShaderResources(0, 2, nullSrvs);
                ctx->CSSetUnorderedAccessViews(0, 1, nullUavs, nullptr);

                ctx->CSSetShader(prevCs, nullptr, 0);
                ctx->CSSetShaderResources(0, 2, prevSrvs);
                ctx->CSSetSamplers(0, 1, prevSamps);
                ctx->CSSetUnorderedAccessViews(0, 1, prevUavs, nullptr);
                if (prevCs) prevCs->Release();
                for (auto* s : prevSrvs) if (s) s->Release();
                for (auto* sm : prevSamps) if (sm) sm->Release();
                for (auto* u : prevUavs) if (u) u->Release();

                sourceForCopy = maskOut_;
            }
        }
    }

    ctx->CopySubresourceRegion(textures_[slot_], static_cast<UINT>(eye), 0, 0, 0, sourceForCopy, 0, nullptr);
    return true;
}

void EyeExporter::Publish(ID3D11DeviceContext* ctx, uint64_t frameId, PoseRingBuffer* ring) {
    if (slot_ < 0 || !ring || frameId == 0) return;
    ID3D11DeviceContext4* ctx4 = nullptr;
    if (FAILED(ctx->QueryInterface(__uuidof(ID3D11DeviceContext4), reinterpret_cast<void**>(&ctx4)))) return;
    ctx4->Signal(fence_, ++value_);
    ctx4->Release();
    // The world is finished here. The GPU starts on it now and draws the desktop interface later.
    ctx->Flush();
    EyePairSlot& slot = ring->eyes.slots[slot_];
    slot.fenceValue = value_;
    std::atomic_thread_fence(std::memory_order_seq_cst);
    slot.frameId = frameId;
    newest_ = slot_;
    slot_ = -1;
}

} // namespace qr
