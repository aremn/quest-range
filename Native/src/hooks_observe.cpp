#include "hooks_observe.hpp"
#include "log.hpp"
#include "pe_resolver.hpp"
#include "pose_consumer.hpp"

#include <MinHook.h>
#include <d3d11.h>
#include <d3d11_1.h>
#include <dxgi.h>
#include <share.h>

#include <algorithm>
#include <atomic>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <filesystem>
#include <mutex>
#include <string>
#include <vector>

namespace {

// WKPDID_D3DDebugObjectName {429b8c22-9188-4b0c-8742-acb0bf85c200}
const GUID kDebugObjectNameGuid = {0x429b8c22, 0x9188, 0x4b0c, {0x87, 0x42, 0xac, 0xb0, 0xbf, 0x85, 0xc2, 0x00}};

using PresentFn = HRESULT(__stdcall*)(IDXGISwapChain* swapChain, UINT syncInterval, UINT flags);
using ClientAddViewsFn = void*(__fastcall*)(
    void* self, void* outResult, void* p3, uint32_t p4,
    void* p5, const uint32_t* viewportRect, const uint32_t* p7);
using EngineAddViewsSplitFn = void(__fastcall*)(void* worldSession, void* splitParams);
using RenderCameraBuilderFn = void(__fastcall*)(
    void* outCamera,
    const float* origin3,
    const float* angles3,
    float zNear,
    float zFar,
    float fov,
    float aspect,
    float subrectLeft,
    float subrectBottom,
    float subrectRight,
    float subrectTop);

using OMSetRenderTargetsFn = void(__stdcall*)(
    ID3D11DeviceContext* ctx, UINT numViews, ID3D11RenderTargetView* const* rtvs, ID3D11DepthStencilView* dsv);
using OMSetRenderTargetsAndUAVsFn = void(__stdcall*)(
    ID3D11DeviceContext* ctx, UINT numRTVs, ID3D11RenderTargetView* const* rtvs, ID3D11DepthStencilView* dsv,
    UINT uavStartSlot, UINT numUAVs, ID3D11UnorderedAccessView* const* uavs, const UINT* uavInitialCounts);
using BeginEventFn = INT(__stdcall*)(ID3DUserDefinedAnnotation* self, LPCWSTR name);
using EndEventFn = INT(__stdcall*)(ID3DUserDefinedAnnotation* self);

PresentFn g_origPresent = nullptr;
ClientAddViewsFn g_origClientAddViews = nullptr;
EngineAddViewsSplitFn g_origEngineAddViews = nullptr;
RenderCameraBuilderFn g_origRenderCameraBuilder = nullptr;
OMSetRenderTargetsFn g_origOMSetRT = nullptr;
OMSetRenderTargetsAndUAVsFn g_origOMSetRTUAV = nullptr;
BeginEventFn g_origBeginEvent = nullptr;
EndEventFn g_origEndEvent = nullptr;

std::atomic<uint64_t> g_presentCount{0};
std::atomic<uint64_t> g_clientAddViewsCount{0};
std::atomic<uint64_t> g_engineAddViewsCount{0};
std::atomic<uint64_t> g_cameraBuildCount{0};

std::mutex g_presentStatsMutex;
LARGE_INTEGER g_qpcFreq{};
LARGE_INTEGER g_lastPresentQpc{};
std::vector<double> g_frameMs;
uint32_t g_lastSwapW = 0;
uint32_t g_lastSwapH = 0;
uint32_t g_lastSwapFmt = 0;

// Stage 2/3: Shared-memory OpenXR pose consumer, stereo submission & pose->Present latency tracker.
qr::PoseRingConsumer g_poseConsumer;
std::atomic<uint64_t> g_pendingFrameId{0};
std::atomic<int64_t> g_pendingQpcPublished{0};
std::atomic<uint32_t> g_activeNativeMode{qr::kModeObserve};
std::vector<double> g_poseToPresentMs;
std::atomic<uint64_t> g_overrideApplyCount{0};

// Stage 3: Dual-eye capture state (captures Left Eye right before View 2 GBuffer, Right Eye right before Panorama UI).
std::atomic<bool> g_stereoFrameQueued{false};
std::atomic<int> g_stereoPassStage{0}; // 0=idle, 1=view1_in_progress, 2=view1_wrote_bb, 3=view2_in_progress, 4=view2_wrote_bb, 5=both_captured
std::atomic<bool> g_dumpStereoPairOnce{false};
std::atomic<bool> g_stereoDumpDone{false};
std::wstring g_stereoOutDir;

ID3D11Device* g_d3dDevice = nullptr;
ID3D11Texture2D* g_lastWorldColorTex = nullptr;
ID3D11Texture2D* g_eyeColorTex[2] = {nullptr, nullptr};
ID3D11Texture2D* g_eyeDepthTex[2] = {nullptr, nullptr};
ID3D11Texture2D* g_lastMainDepthTex = nullptr;
uint32_t g_eyeTexW = 0;
uint32_t g_eyeTexH = 0;
DXGI_FORMAT g_eyeColorFmt = DXGI_FORMAT_UNKNOWN;
DXGI_FORMAT g_eyeDepthFmt = DXGI_FORMAT_UNKNOWN;
std::atomic<uint64_t> g_stereoSubmitCount{0};
std::atomic<uint64_t> g_stereoPairsCaptured{0};
std::atomic<uint64_t> g_stereoSingleViewFallbacks{0};
std::atomic<bool> g_stereoGraphArmed{false};
std::wstring g_stereoGraphLogPath;
std::wstring g_stereoLeftBmpPath;
std::wstring g_stereoRightBmpPath;

bool IsTexUnnamedFullSize(ID3D11View* view, ID3D11Texture2D** outTex, uint32_t expectedW, uint32_t expectedH) {
    if (!view || expectedW == 0 || expectedH == 0) return false;
    ID3D11Resource* res = nullptr;
    view->GetResource(&res);
    if (!res) return false;

    char dbgName[256] = {};
    UINT nameSz = sizeof(dbgName) - 1;
    HRESULT hr = res->GetPrivateData(kDebugObjectNameGuid, &nameSz, dbgName);
    bool hasName = (hr == DXGI_ERROR_MORE_DATA) || (SUCCEEDED(hr) && nameSz > 0 && dbgName[0] != '\0');
    if (hasName) {
        res->Release();
        return false;
    }

    ID3D11Texture2D* tex = nullptr;
    bool ok = false;
    if (SUCCEEDED(res->QueryInterface(__uuidof(ID3D11Texture2D), reinterpret_cast<void**>(&tex))) && tex) {
        D3D11_TEXTURE2D_DESC d{};
        tex->GetDesc(&d);
        if (d.Width == expectedW && d.Height == expectedH && d.ArraySize == 1) {
            ok = true;
            if (outTex) {
                *outTex = tex;
                tex = nullptr; // transfer ref
            }
        }
        if (tex) tex->Release();
    }
    res->Release();
    return ok;
}

bool IsTexFullSize(ID3D11View* view, uint32_t expectedW, uint32_t expectedH) {
    if (!view || expectedW == 0 || expectedH == 0) return false;
    ID3D11Resource* res = nullptr;
    view->GetResource(&res);
    if (!res) return false;
    ID3D11Texture2D* tex = nullptr;
    bool ok = false;
    if (SUCCEEDED(res->QueryInterface(__uuidof(ID3D11Texture2D), reinterpret_cast<void**>(&tex))) && tex) {
        D3D11_TEXTURE2D_DESC d{};
        tex->GetDesc(&d);
        ok = (d.Width == expectedW && d.Height == expectedH);
        tex->Release();
    }
    res->Release();
    return ok;
}

ID3D11Texture2D* GetViewTexture2D(ID3D11View* view) {
    if (!view) return nullptr;
    ID3D11Resource* res = nullptr;
    view->GetResource(&res);
    if (!res) return nullptr;
    ID3D11Texture2D* tex = nullptr;
    res->QueryInterface(__uuidof(ID3D11Texture2D), reinterpret_cast<void**>(&tex));
    res->Release();
    return tex;
}

void EnsureEyeTextures(ID3D11Device* dev, ID3D11Texture2D* colorSrc, ID3D11Texture2D* depthSrc);
void SaveTextureToBmp(ID3D11Device* dev, ID3D11DeviceContext* ctx, ID3D11Texture2D* src, const std::wstring& path);

void CaptureEyeSnapshot(ID3D11DeviceContext* ctx, int eyeIndex) {
    if (!ctx || !g_d3dDevice || !g_lastWorldColorTex || eyeIndex < 0 || eyeIndex > 1) return;
    EnsureEyeTextures(g_d3dDevice, g_lastWorldColorTex, g_lastMainDepthTex);
    if (g_eyeColorTex[eyeIndex]) {
        ctx->CopyResource(g_eyeColorTex[eyeIndex], g_lastWorldColorTex);
    }
    if (g_eyeDepthTex[eyeIndex] && g_lastMainDepthTex) {
        ctx->CopyResource(g_eyeDepthTex[eyeIndex], g_lastMainDepthTex);
    }
    if (eyeIndex == 1) {
        uint64_t pairs = g_stereoPairsCaptured.fetch_add(1, std::memory_order_relaxed) + 1;
        if (pairs == 1 || (pairs % 120) == 0) {
            qr::Logf("[Stage3] Captured stereo eye pair #%llu (%ux%u colorFmt=%u depthFmt=%u)",
                static_cast<unsigned long long>(pairs), g_eyeTexW, g_eyeTexH,
                static_cast<unsigned>(g_eyeColorFmt), static_cast<unsigned>(g_eyeDepthFmt));
        }
        if (g_dumpStereoPairOnce.load(std::memory_order_relaxed) && !g_stereoDumpDone.exchange(true)) {
            SaveTextureToBmp(g_d3dDevice, ctx, g_eyeColorTex[0], g_stereoLeftBmpPath);
            SaveTextureToBmp(g_d3dDevice, ctx, g_eyeColorTex[1], g_stereoRightBmpPath);
            qr::Logf("[Stage3] Dumped stereo pair BMPs (left & right) at pair #%llu", static_cast<unsigned long long>(pairs));
        }
    }
}

void EnsureEyeTextures(ID3D11Device* dev, ID3D11Texture2D* colorSrc, ID3D11Texture2D* depthSrc) {
    if (!dev || !colorSrc) return;
    D3D11_TEXTURE2D_DESC cd{};
    colorSrc->GetDesc(&cd);
    if (g_eyeColorTex[0] && g_eyeTexW == cd.Width && g_eyeTexH == cd.Height && g_eyeColorFmt == cd.Format) {
        if (depthSrc && !g_eyeDepthTex[0]) {
            D3D11_TEXTURE2D_DESC dd{};
            depthSrc->GetDesc(&dd);
            dd.BindFlags = D3D11_BIND_SHADER_RESOURCE;
            dd.MiscFlags = 0;
            dd.Usage = D3D11_USAGE_DEFAULT;
            dd.CPUAccessFlags = 0;
            dev->CreateTexture2D(&dd, nullptr, &g_eyeDepthTex[0]);
            dev->CreateTexture2D(&dd, nullptr, &g_eyeDepthTex[1]);
            g_eyeDepthFmt = dd.Format;
        }
        return;
    }
    for (int i = 0; i < 2; ++i) {
        if (g_eyeColorTex[i]) { g_eyeColorTex[i]->Release(); g_eyeColorTex[i] = nullptr; }
        if (g_eyeDepthTex[i]) { g_eyeDepthTex[i]->Release(); g_eyeDepthTex[i] = nullptr; }
    }
    D3D11_TEXTURE2D_DESC eyeDesc = cd;
    if (eyeDesc.Format == DXGI_FORMAT_R8G8B8A8_TYPELESS) {
        eyeDesc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    }
    eyeDesc.BindFlags = D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_RENDER_TARGET;
    eyeDesc.MiscFlags = 0;
    eyeDesc.Usage = D3D11_USAGE_DEFAULT;
    eyeDesc.CPUAccessFlags = 0;
    if (SUCCEEDED(dev->CreateTexture2D(&eyeDesc, nullptr, &g_eyeColorTex[0])) &&
        SUCCEEDED(dev->CreateTexture2D(&eyeDesc, nullptr, &g_eyeColorTex[1]))) {
        g_eyeTexW = cd.Width;
        g_eyeTexH = cd.Height;
        g_eyeColorFmt = eyeDesc.Format;
        qr::Logf("[Stage3] Allocated per-eye D3D11 textures %ux%u fmt=%u", g_eyeTexW, g_eyeTexH, static_cast<unsigned>(g_eyeColorFmt));
    }
    if (depthSrc) {
        D3D11_TEXTURE2D_DESC dd{};
        depthSrc->GetDesc(&dd);
        dd.BindFlags = D3D11_BIND_SHADER_RESOURCE;
        dd.MiscFlags = 0;
        dd.Usage = D3D11_USAGE_DEFAULT;
        dd.CPUAccessFlags = 0;
        dev->CreateTexture2D(&dd, nullptr, &g_eyeDepthTex[0]);
        dev->CreateTexture2D(&dd, nullptr, &g_eyeDepthTex[1]);
        g_eyeDepthFmt = dd.Format;
    }
}

void SaveTextureToBmp(ID3D11Device* dev, ID3D11DeviceContext* ctx, ID3D11Texture2D* src, const std::wstring& path) {
    if (!dev || !ctx || !src) return;
    D3D11_TEXTURE2D_DESC d{};
    src->GetDesc(&d);
    D3D11_TEXTURE2D_DESC sd = d;
    if (sd.Format == DXGI_FORMAT_R8G8B8A8_TYPELESS) {
        sd.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    }
    sd.Usage = D3D11_USAGE_STAGING;
    sd.BindFlags = 0;
    sd.MiscFlags = 0;
    sd.CPUAccessFlags = D3D11_CPU_ACCESS_READ;

    ID3D11Texture2D* staging = nullptr;
    if (FAILED(dev->CreateTexture2D(&sd, nullptr, &staging)) || !staging) return;
    ctx->CopyResource(staging, src);

    D3D11_MAPPED_SUBRESOURCE mapped{};
    if (SUCCEEDED(ctx->Map(staging, 0, D3D11_MAP_READ, 0, &mapped))) {
        const uint32_t w = d.Width, h = d.Height;
        const uint32_t rowBytes = w * 3;
        const uint32_t padRow = (rowBytes + 3u) & ~3u;
        const uint32_t imgSize = padRow * h;
        const uint32_t fileSize = 54u + imgSize;

        uint8_t hdr[54] = {};
        hdr[0] = 'B'; hdr[1] = 'M';
        std::memcpy(hdr + 2, &fileSize, 4);
        uint32_t offBits = 54;
        std::memcpy(hdr + 10, &offBits, 4);
        uint32_t biSize = 40;
        std::memcpy(hdr + 14, &biSize, 4);
        int32_t biW = static_cast<int32_t>(w);
        int32_t biH = -static_cast<int32_t>(h); // top-down
        std::memcpy(hdr + 18, &biW, 4);
        std::memcpy(hdr + 22, &biH, 4);
        uint16_t planes = 1, bpp = 24;
        std::memcpy(hdr + 26, &planes, 2);
        std::memcpy(hdr + 28, &bpp, 2);
        std::memcpy(hdr + 34, &imgSize, 4);

        bool isBgra = (d.Format == DXGI_FORMAT_B8G8R8A8_UNORM || d.Format == DXGI_FORMAT_B8G8R8A8_UNORM_SRGB || d.Format == DXGI_FORMAT_B8G8R8A8_TYPELESS);
        std::vector<uint8_t> row(padRow, 0);
        FILE* f = _wfsopen(path.c_str(), L"wb", _SH_DENYNO);
        uint64_t nonZero = 0;
        if (f) {
            std::fwrite(hdr, 1, sizeof(hdr), f);
            const auto* base = static_cast<const uint8_t*>(mapped.pData);
            for (uint32_t y = 0; y < h; ++y) {
                const uint8_t* s = base + static_cast<size_t>(y) * mapped.RowPitch;
                for (uint32_t x = 0; x < w; ++x) {
                    uint8_t c0, c1, c2;
                    if (isBgra) {
                        c0 = s[x * 4 + 0];
                        c1 = s[x * 4 + 1];
                        c2 = s[x * 4 + 2];
                    } else {
                        c0 = s[x * 4 + 2];
                        c1 = s[x * 4 + 1];
                        c2 = s[x * 4 + 0];
                    }
                    row[x * 3 + 0] = c0;
                    row[x * 3 + 1] = c1;
                    row[x * 3 + 2] = c2;
                    if ((c0 | c1 | c2) != 0) ++nonZero;
                }
                std::fwrite(row.data(), 1, padRow, f);
            }
            std::fclose(f);
            qr::Logf("[Stage3] Saved BMP %ux%u (fmt=%u mips=%u msaa=%u bind=0x%x misc=0x%x nonZero=%llu/%llu)",
                w, h, static_cast<unsigned>(d.Format), d.MipLevels, d.SampleDesc.Count,
                d.BindFlags, d.MiscFlags, static_cast<unsigned long long>(nonZero),
                static_cast<unsigned long long>(w) * h);
        }
        ctx->Unmap(staging, 0);
    }
    staging->Release();
}

// Stage 1: Lightweight 1-frame live DX11 render-graph capture (replaces RenderDoc when Dota+RenderDoc conflicts).
std::atomic<bool> g_dx11GraphHooksInstalled{false};
std::atomic<int> g_graphCaptureState{0}; // 0=waiting, 1=armed(next Present), 2=recording, 3=done
std::mutex g_graphMutex;
std::vector<std::string> g_graphLines;
std::atomic<int> g_eventDepth{0};
std::wstring g_graphLogPath;

std::string DescribeResource(ID3D11View* view) {
    if (!view) return "null";
    ID3D11Resource* res = nullptr;
    view->GetResource(&res);
    if (!res) return "view(no-res)";

    char dbgName[128] = {};
    UINT nameSz = sizeof(dbgName) - 1;
    if (FAILED(res->GetPrivateData(kDebugObjectNameGuid, &nameSz, dbgName))) {
        nameSz = sizeof(dbgName) - 1;
        if (FAILED(view->GetPrivateData(kDebugObjectNameGuid, &nameSz, dbgName))) {
            dbgName[0] = '\0';
        }
    }
    dbgName[sizeof(dbgName) - 1] = '\0';

    char buf[256] = {};
    D3D11_RESOURCE_DIMENSION dim = D3D11_RESOURCE_DIMENSION_UNKNOWN;
    res->GetType(&dim);
    if (dim == D3D11_RESOURCE_DIMENSION_TEXTURE2D) {
        ID3D11Texture2D* tex = nullptr;
        if (SUCCEEDED(res->QueryInterface(__uuidof(ID3D11Texture2D), reinterpret_cast<void**>(&tex))) && tex) {
            D3D11_TEXTURE2D_DESC d{};
            tex->GetDesc(&d);
            std::snprintf(buf, sizeof(buf), "tex@%p(%ux%u arr=%u fmt=%u bind=0x%x%s%s%s)",
                static_cast<void*>(res), d.Width, d.Height, d.ArraySize,
                static_cast<unsigned>(d.Format), d.BindFlags,
                dbgName[0] ? " \"" : "", dbgName, dbgName[0] ? "\"" : "");
            tex->Release();
        }
    } else {
        std::snprintf(buf, sizeof(buf), "res@%p(dim=%d%s%s%s)",
            static_cast<void*>(res), static_cast<int>(dim),
            dbgName[0] ? " \"" : "", dbgName, dbgName[0] ? "\"" : "");
    }
    res->Release();
    return buf;
}

void RecordGraphLine(std::string line) {
    std::lock_guard lock(g_graphMutex);
    if (g_graphLines.size() < 4000) {
        g_graphLines.push_back(std::move(line));
    }
}

void FlushGraphLog() {
    std::lock_guard lock(g_graphMutex);
    if (g_graphLogPath.empty()) return;
    FILE* f = _wfsopen(g_graphLogPath.c_str(), L"w", _SH_DENYNO);
    if (!f) return;
    for (const auto& s : g_graphLines) {
        std::fprintf(f, "%s\n", s.c_str());
    }
    std::fflush(f);
    std::fclose(f);
    qr::Logf("[RenderGraph] Captured 1 live DX11 frame (%zu events) -> qr_rendergraph.log", g_graphLines.size());
}

void __stdcall HookOMSetRenderTargets(
    ID3D11DeviceContext* ctx, UINT numViews, ID3D11RenderTargetView* const* rtvs, ID3D11DepthStencilView* dsv) {
    if (g_graphCaptureState.load(std::memory_order_relaxed) == 2) {
        int d = std::clamp(g_eventDepth.load(std::memory_order_relaxed), 0, 8);
        std::string line(static_cast<size_t>(d) * 2, ' ');
        line += "OMSetRT(ctx=";
        char pbuf[32];
        std::snprintf(pbuf, sizeof(pbuf), "%p", static_cast<void*>(ctx));
        line += pbuf;
        line += ", n=" + std::to_string(numViews) + "): ";
        for (UINT i = 0; i < numViews && i < 8; ++i) {
            if (i > 0) line += ", ";
            line += "RT" + std::to_string(i) + "=" + DescribeResource(rtvs ? rtvs[i] : nullptr);
        }
        if (dsv) {
            line += " | DSV=" + DescribeResource(dsv);
        }
        RecordGraphLine(std::move(line));
    }

    // Call original OMSetRenderTargets FIRST so the previous RT (g_lastWorldColorTex) is cleanly unbound before CopyResource!
    g_origOMSetRT(ctx, numViews, rtvs, dsv);

    // Stage 3: Per-eye GPU snapshot state machine (runs only while stereo mode is active).
    if (g_activeNativeMode.load(std::memory_order_relaxed) == qr::kModeStereo && g_d3dDevice) {
        int st = g_stereoPassStage.load(std::memory_order_relaxed);
        const uint32_t sw = g_lastSwapW;
        const uint32_t sh = g_lastSwapH;
        if (st == 0 || st == 25) {
            // Detect start of World View GBuffer MRT (3 full-res RTs + full-res DSV).
            if (numViews == 3 && rtvs && rtvs[0] && dsv && IsTexFullSize(rtvs[0], sw, sh)) {
                ID3D11Texture2D* dtex = GetViewTexture2D(dsv);
                if (dtex) {
                    if (g_lastMainDepthTex) g_lastMainDepthTex->Release();
                    g_lastMainDepthTex = dtex;
                }
                g_stereoPassStage.store(st == 0 ? 1 : 3, std::memory_order_relaxed);
            }
        } else if (st == 1 || st == 3) {
            // Detect World View writing final tonemapped HUD-free color to unnamed full-res output_color_back_buffer.
            if (numViews == 1 && rtvs && rtvs[0] && dsv == nullptr) {
                ID3D11Texture2D* wtex = nullptr;
                if (IsTexUnnamedFullSize(rtvs[0], &wtex, sw, sh)) {
                    if (g_lastWorldColorTex) g_lastWorldColorTex->Release();
                    g_lastWorldColorTex = wtex;
                    g_stereoPassStage.store(st == 1 ? 2 : 4, std::memory_order_relaxed);
                }
            }
        } else if (st == 2 || st == 4) {
            // Stay in stage 2/4 only while the current world view continues binding g_lastWorldColorTex without DSV.
            // As soon as ANY other RT binds OR DSV attaches (Panorama UI / debug overlay pass), snapshot the HUD-free eye!
            ID3D11Texture2D* curRt0 = (numViews >= 1 && rtvs && rtvs[0]) ? GetViewTexture2D(rtvs[0]) : nullptr;
            bool stillWorldColor = (curRt0 != nullptr && curRt0 == g_lastWorldColorTex && dsv == nullptr);
            if (curRt0) curRt0->Release();

            if (!stillWorldColor) {
                if (st == 2) {
                    CaptureEyeSnapshot(ctx, 0);
                    if (numViews == 3 && rtvs && rtvs[0] && dsv && IsTexFullSize(rtvs[0], sw, sh)) {
                        ID3D11Texture2D* dtex = GetViewTexture2D(dsv);
                        if (dtex) {
                            if (g_lastMainDepthTex) g_lastMainDepthTex->Release();
                            g_lastMainDepthTex = dtex;
                        }
                        g_stereoPassStage.store(3, std::memory_order_relaxed);
                    } else {
                        g_stereoPassStage.store(25, std::memory_order_relaxed);
                    }
                } else {
                    CaptureEyeSnapshot(ctx, 1);
                    g_stereoPassStage.store(5, std::memory_order_relaxed);
                }
            }
        }
    }
}

void __stdcall HookOMSetRenderTargetsAndUAVs(
    ID3D11DeviceContext* ctx, UINT numRTVs, ID3D11RenderTargetView* const* rtvs, ID3D11DepthStencilView* dsv,
    UINT uavStartSlot, UINT numUAVs, ID3D11UnorderedAccessView* const* uavs, const UINT* uavInitialCounts) {
    if (g_graphCaptureState.load(std::memory_order_relaxed) == 2) {
        int d = std::clamp(g_eventDepth.load(std::memory_order_relaxed), 0, 8);
        std::string line(static_cast<size_t>(d) * 2, ' ');
        line += "OMSetRTUAV(nRT=" + std::to_string(numRTVs) + ", nUAV=" + std::to_string(numUAVs) + "): ";
        for (UINT i = 0; i < numRTVs && i < 8 && numRTVs != D3D11_KEEP_RENDER_TARGETS_AND_DEPTH_STENCIL; ++i) {
            if (i > 0) line += ", ";
            line += "RT" + std::to_string(i) + "=" + DescribeResource(rtvs ? rtvs[i] : nullptr);
        }
        if (dsv) line += " | DSV=" + DescribeResource(dsv);
        RecordGraphLine(std::move(line));
    }
    g_origOMSetRTUAV(ctx, numRTVs, rtvs, dsv, uavStartSlot, numUAVs, uavs, uavInitialCounts);
}

INT __stdcall HookBeginEvent(ID3DUserDefinedAnnotation* self, LPCWSTR name) {
    if (g_graphCaptureState.load(std::memory_order_relaxed) == 2) {
        int d = std::clamp(g_eventDepth.fetch_add(1, std::memory_order_relaxed), 0, 8);
        char utf8[256] = {};
        if (name) {
            WideCharToMultiByte(CP_UTF8, 0, name, -1, utf8, sizeof(utf8), nullptr, nullptr);
        }
        std::string line(static_cast<size_t>(d) * 2, ' ');
        line += "EVENT [";
        line += utf8;
        line += "]";
        RecordGraphLine(std::move(line));
    }
    return g_origBeginEvent(self, name);
}

INT __stdcall HookEndEvent(ID3DUserDefinedAnnotation* self) {
    if (g_graphCaptureState.load(std::memory_order_relaxed) == 2) {
        int cur = g_eventDepth.load(std::memory_order_relaxed);
        if (cur > 0) g_eventDepth.fetch_sub(1, std::memory_order_relaxed);
    }
    return g_origEndEvent(self);
}

void InstallDx11ContextGraphHooksOnce(IDXGISwapChain* sc) {
    if (g_dx11GraphHooksInstalled.exchange(true)) return;
    if (!sc) return;

    ID3D11Device* dev = nullptr;
    if (FAILED(sc->GetDevice(__uuidof(ID3D11Device), reinterpret_cast<void**>(&dev))) || !dev) return;

    ID3D11DeviceContext* ctx = nullptr;
    dev->GetImmediateContext(&ctx);
    if (ctx) {
        void** ctxVtbl = *reinterpret_cast<void***>(ctx);
        void* pOMSetRT = ctxVtbl[33];    // ID3D11DeviceContext::OMSetRenderTargets
        void* pOMSetRTUAV = ctxVtbl[34]; // ID3D11DeviceContext::OMSetRenderTargetsAndUnorderedAccessViews

        bool ok = MH_CreateHook(pOMSetRT, reinterpret_cast<void*>(&HookOMSetRenderTargets), reinterpret_cast<void**>(&g_origOMSetRT)) == MH_OK &&
                  MH_CreateHook(pOMSetRTUAV, reinterpret_cast<void*>(&HookOMSetRenderTargetsAndUAVs), reinterpret_cast<void**>(&g_origOMSetRTUAV)) == MH_OK;

        ID3DUserDefinedAnnotation* annot = nullptr;
        if (ok && SUCCEEDED(ctx->QueryInterface(__uuidof(ID3DUserDefinedAnnotation), reinterpret_cast<void**>(&annot))) && annot) {
            void** aVtbl = *reinterpret_cast<void***>(annot);
            ok = ok &&
                 MH_CreateHook(aVtbl[3], reinterpret_cast<void*>(&HookBeginEvent), reinterpret_cast<void**>(&g_origBeginEvent)) == MH_OK &&
                 MH_CreateHook(aVtbl[4], reinterpret_cast<void*>(&HookEndEvent), reinterpret_cast<void**>(&g_origEndEvent)) == MH_OK;
            annot->Release();
        }
        if (ok && MH_EnableHook(MH_ALL_HOOKS) == MH_OK) {
            qr::Logf("[RenderGraph] DX11 OMSetRenderTargets + Annotation hooks ready (0-overhead until 1-frame capture).");
        }
        ctx->Release();
    }
    dev->Release();
}

void LogSwapChainInfo(IDXGISwapChain* sc) {
    if (!sc) return;
    DXGI_SWAP_CHAIN_DESC desc{};
    if (FAILED(sc->GetDesc(&desc))) return;
    if (desc.BufferDesc.Width == g_lastSwapW &&
        desc.BufferDesc.Height == g_lastSwapH &&
        static_cast<uint32_t>(desc.BufferDesc.Format) == g_lastSwapFmt) {
        return;
    }
    g_lastSwapW = desc.BufferDesc.Width;
    g_lastSwapH = desc.BufferDesc.Height;
    g_lastSwapFmt = static_cast<uint32_t>(desc.BufferDesc.Format);

    char adapterName[128] = "unknown";
    LUID adapterLuid{};
    ID3D11Device* dev = nullptr;
    if (SUCCEEDED(sc->GetDevice(__uuidof(ID3D11Device), reinterpret_cast<void**>(&dev))) && dev) {
        IDXGIDevice* dxgiDev = nullptr;
        if (SUCCEEDED(dev->QueryInterface(__uuidof(IDXGIDevice), reinterpret_cast<void**>(&dxgiDev))) && dxgiDev) {
            IDXGIAdapter* adapter = nullptr;
            if (SUCCEEDED(dxgiDev->GetAdapter(&adapter)) && adapter) {
                DXGI_ADAPTER_DESC ad{};
                if (SUCCEEDED(adapter->GetDesc(&ad))) {
                    WideCharToMultiByte(CP_UTF8, 0, ad.Description, -1, adapterName, sizeof(adapterName), nullptr, nullptr);
                    adapterLuid = ad.AdapterLuid;
                }
                adapter->Release();
            }
            dxgiDev->Release();
        }
        dev->Release();
    }

    qr::Logf("[Present] SwapChain %ux%u fmt=%u buffers=%u windowed=%d adapter='%s' LUID=%08x:%08x",
        desc.BufferDesc.Width, desc.BufferDesc.Height,
        static_cast<unsigned>(desc.BufferDesc.Format),
        desc.BufferCount, desc.Windowed, adapterName,
        static_cast<unsigned>(adapterLuid.HighPart),
        static_cast<unsigned>(adapterLuid.LowPart));
}

HRESULT __stdcall HookPresent(IDXGISwapChain* swapChain, UINT syncInterval, UINT flags) {
    uint64_t n = g_presentCount.fetch_add(1, std::memory_order_relaxed) + 1;
    LARGE_INTEGER now{};
    QueryPerformanceCounter(&now);

    if (n == 1) {
        InstallDx11ContextGraphHooksOnce(swapChain);
        if (!g_d3dDevice && swapChain) {
            swapChain->GetDevice(__uuidof(ID3D11Device), reinterpret_cast<void**>(&g_d3dDevice));
        }
    }

    // Stage 3: Finalize Right Eye if Panorama didn't bind another RT before Present, and reset pass stage for next frame.
    if (g_activeNativeMode.load(std::memory_order_relaxed) == qr::kModeStereo) {
        int st = g_stereoPassStage.exchange(0, std::memory_order_acq_rel);
        if (st == 4 && g_d3dDevice) {
            ID3D11DeviceContext* ctx = nullptr;
            g_d3dDevice->GetImmediateContext(&ctx);
            if (ctx) {
                CaptureEyeSnapshot(ctx, 1);
                ctx->Release();
            }
        } else if (st == 2 || st == 25) {
            uint64_t fb = g_stereoSingleViewFallbacks.fetch_add(1, std::memory_order_relaxed) + 1;
            if (fb <= 5 || (fb % 120) == 0) {
                qr::Logf("[Stage3] Note: Present reached at stage=%d (only 1 GPU world view observed, count=%llu)",
                    st, static_cast<unsigned long long>(fb));
            }
        }
    } else {
        g_stereoPassStage.store(0, std::memory_order_relaxed);
    }

    // Advance 1-frame live DX11 render-graph capture state machine cleanly on Present boundaries.
    int gstate = g_graphCaptureState.load(std::memory_order_relaxed);
    if (gstate == 2) {
        RecordGraphLine("=== PRESENT ===");
        g_graphCaptureState.store(3, std::memory_order_release);
        FlushGraphLog();
    } else if (gstate == 1) {
        g_eventDepth.store(0, std::memory_order_relaxed);
        {
            std::lock_guard lock(g_graphMutex);
            g_graphLines.clear();
            g_graphLines.push_back("=== FRAME START ===");
        }
        g_graphCaptureState.store(2, std::memory_order_release);
    }

    {
        std::lock_guard lock(g_presentStatsMutex);
        if (n == 1 || (n % 120) == 0) {
            LogSwapChainInfo(swapChain);
        }

        // Measure Stage 2 pose->Present latency if a pose was consumed this frame.
        int64_t pubQpc = g_pendingQpcPublished.exchange(0, std::memory_order_acq_rel);
        uint64_t fid = g_pendingFrameId.load(std::memory_order_relaxed);
        if (pubQpc > 0 && g_qpcFreq.QuadPart > 0) {
            int64_t deltaUs = (now.QuadPart - pubQpc) * 1000000LL / g_qpcFreq.QuadPart;
            double deltaMs = static_cast<double>(deltaUs) / 1000.0;
            g_poseToPresentMs.push_back(deltaMs);
            int64_t p50Us = deltaUs, p95Us = deltaUs;
            if (g_poseToPresentMs.size() >= 60) {
                std::sort(g_poseToPresentMs.begin(), g_poseToPresentMs.end());
                double p50 = g_poseToPresentMs[g_poseToPresentMs.size() * 50 / 100];
                double p95 = g_poseToPresentMs[g_poseToPresentMs.size() * 95 / 100];
                double p99 = g_poseToPresentMs[g_poseToPresentMs.size() * 99 / 100];
                p50Us = static_cast<int64_t>(p50 * 1000.0);
                p95Us = static_cast<int64_t>(p95 * 1000.0);
                qr::Logf("[Stage2 Latency] pose->Present (N=%zu): p50=%.2f ms, p95=%.2f ms, p99=%.2f ms (overrides=%llu)",
                    g_poseToPresentMs.size(), p50, p95, p99,
                    static_cast<unsigned long long>(g_overrideApplyCount.load(std::memory_order_relaxed)));
                g_poseToPresentMs.clear();
            }
            g_poseConsumer.WriteTelemetry(fid, deltaUs, p50Us, p95Us, static_cast<uint32_t>(n),
                static_cast<qr::NativeActiveMode>(g_activeNativeMode.load(std::memory_order_relaxed)));
        } else if ((n % 30) == 0) {
            g_poseConsumer.WriteTelemetry(fid, 0, 0, 0, static_cast<uint32_t>(n), qr::kModeObserve);
        }

        if (g_lastPresentQpc.QuadPart != 0 && g_qpcFreq.QuadPart != 0) {
            double ms = 1000.0 * static_cast<double>(now.QuadPart - g_lastPresentQpc.QuadPart) / static_cast<double>(g_qpcFreq.QuadPart);
            g_frameMs.push_back(ms);
            if (g_frameMs.size() >= 120) {
                std::sort(g_frameMs.begin(), g_frameMs.end());
                double p50 = g_frameMs[g_frameMs.size() * 50 / 100];
                double p95 = g_frameMs[g_frameMs.size() * 95 / 100];
                double p99 = g_frameMs[g_frameMs.size() * 99 / 100];
                qr::Logf("[Present] frames=%llu sync=%u dt_ms p50=%.2f p95=%.2f p99=%.2f (clientViews=%llu engineViews=%llu camBuilds=%llu)",
                    static_cast<unsigned long long>(n), syncInterval, p50, p95, p99,
                    static_cast<unsigned long long>(g_clientAddViewsCount.load(std::memory_order_relaxed)),
                    static_cast<unsigned long long>(g_engineAddViewsCount.load(std::memory_order_relaxed)),
                    static_cast<unsigned long long>(g_cameraBuildCount.load(std::memory_order_relaxed)));
                g_frameMs.clear();
            }
        }
        g_lastPresentQpc = now;
    }

    return g_origPresent(swapChain, syncInterval, flags);
}

void* __fastcall HookClientAddViews(
    void* self, void* outResult, void* p3, uint32_t p4,
    void* p5, const uint32_t* viewportRect, const uint32_t* p7) {
    uint64_t n = g_clientAddViewsCount.fetch_add(1, std::memory_order_relaxed) + 1;
    if (n <= 3 || (n % 240) == 0) {
        if (viewportRect) {
            qr::Logf("[ClientAddViews] #%llu tid=%lu rect=[%u,%u,%u,%u,%u]",
                static_cast<unsigned long long>(n),
                static_cast<unsigned long>(GetCurrentThreadId()),
                viewportRect[0], viewportRect[1], viewportRect[2], viewportRect[3], viewportRect[4]);
        }
    }
    return g_origClientAddViews(self, outResult, p3, p4, p5, viewportRect, p7);
}

void SafeDumpSplitParams(uint64_t callNum, const void* splitParams, const char* tag) {
    __try {
        const auto* words = reinterpret_cast<const uint64_t*>(splitParams);
        int32_t slot = static_cast<int32_t>(words[1]);
        double frameTime = 0.0;
        std::memcpy(&frameTime, &words[3], sizeof(double));
        const auto* viewSetup = reinterpret_cast<const uint8_t*>(words[4]);

        if (viewSetup) {
            auto f32 = [&](size_t off) {
                float v = 0.0f;
                std::memcpy(&v, viewSetup + off, 4);
                return v;
            };
            uint8_t flags = viewSetup[0x551];
            qr::Logf("[EngineAddViews%s] #%llu tid=%lu slot=%d t=%.3f | fov=%.2f pos=(%.2f,%.2f,%.2f) ang=(%.2f,%.2f,%.2f) near=%.2f far=%.1f asp=%.4f flags=0x%02x",
                tag,
                static_cast<unsigned long long>(callNum),
                static_cast<unsigned long>(GetCurrentThreadId()),
                slot, frameTime,
                f32(0x498),
                f32(0x4a0), f32(0x4a4), f32(0x4a8),
                f32(0x4b8), f32(0x4bc), f32(0x4c0),
                f32(0x4c4), f32(0x4c8), f32(0x4d4),
                static_cast<unsigned>(flags));
        }
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        qr::Logf("[EngineAddViews] #%llu SEH while inspecting splitParams", static_cast<unsigned long long>(callNum));
    }
}

struct SavedViewSetup {
    float origin[3];
    float angles[3];
    float cullOrigin[3];
    float cullAngles[3];
    float fov;
    bool valid;
};

SavedViewSetup SafeSaveViewSetup(const void* splitParams) {
    SavedViewSetup s{};
    __try {
        const auto* words = reinterpret_cast<const uint64_t*>(splitParams);
        const auto* vs = reinterpret_cast<const uint8_t*>(words[4]);
        if (!vs) return s;
        std::memcpy(s.origin, vs + 0x4a0, 12);
        std::memcpy(s.angles, vs + 0x4b8, 12);
        std::memcpy(s.cullOrigin, vs + 0x554, 12);
        std::memcpy(s.cullAngles, vs + 0x560, 12);
        std::memcpy(&s.fov, vs + 0x498, 4);
        s.valid = true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        s.valid = false;
    }
    return s;
}

bool SafeApplyEyeToViewSetup(void* splitParams, const SavedViewSetup& base,
    const float headOff[3], const float eyeOff[3], const float ang[3], float fovDeg) {
    __try {
        const auto* words = reinterpret_cast<const uint64_t*>(splitParams);
        auto* vs = reinterpret_cast<uint8_t*>(words[4]);
        if (!vs) return false;

        float orig[3] = {
            base.origin[0] + headOff[0] + eyeOff[0],
            base.origin[1] + headOff[1] + eyeOff[1],
            base.origin[2] + headOff[2] + eyeOff[2]
        };
        std::memcpy(vs + 0x4a0, orig, 12);
        std::memcpy(vs + 0x554, orig, 12);
        std::memcpy(vs + 0x4b8, ang, 12);
        std::memcpy(vs + 0x560, ang, 12);
        if (fovDeg > 20.0f && fovDeg < 150.0f) {
            std::memcpy(vs + 0x498, &fovDeg, 4);
        } else {
            std::memcpy(vs + 0x498, &base.fov, 4);
        }
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        return false;
    }
}

void SafeRestoreViewSetup(void* splitParams, const SavedViewSetup& base) {
    if (!base.valid) return;
    __try {
        const auto* words = reinterpret_cast<const uint64_t*>(splitParams);
        auto* vs = reinterpret_cast<uint8_t*>(words[4]);
        if (!vs) return;
        std::memcpy(vs + 0x4a0, base.origin, 12);
        std::memcpy(vs + 0x4b8, base.angles, 12);
        std::memcpy(vs + 0x554, base.cullOrigin, 12);
        std::memcpy(vs + 0x560, base.cullAngles, 12);
        std::memcpy(vs + 0x498, &base.fov, 4);
    } __except (EXCEPTION_EXECUTE_HANDLER) {
    }
}

std::atomic<uint64_t> g_lastCamLogTick{0};
float g_lastLoggedPitch = -9999.0f;
float g_lastLoggedYaw = -9999.0f;

void __fastcall HookEngineAddViewsSplit(void* worldSession, void* splitParams) {
    uint64_t n = g_engineAddViewsCount.fetch_add(1, std::memory_order_relaxed) + 1;

    // Stage 2/3: Check shared memory for an active OpenXR pose (mono or dual-eye stereo on the SAME tick).
    if (splitParams) {
        LARGE_INTEGER now{};
        QueryPerformanceCounter(&now);
        qr::PoseRingSlot pose{};
        if (g_poseConsumer.TryReadLatest(pose, now.QuadPart, g_qpcFreq.QuadPart)) {
            SavedViewSetup base = SafeSaveViewSetup(splitParams);
            if (base.valid && pose.eyeMode == 2) {
                // Stage 3: Same-tick dual-eye submission (View 1 = Left Eye, View 2 = Right Eye).
                g_activeNativeMode.store(qr::kModeStereo, std::memory_order_relaxed);
                g_pendingFrameId.store(pose.frameId, std::memory_order_relaxed);
                g_pendingQpcPublished.store(pose.qpcPublished, std::memory_order_release);
                uint64_t sc = g_stereoSubmitCount.fetch_add(1, std::memory_order_relaxed) + 1;

                // Arm 1-frame stereo DX11 render-graph + BMP pair dump once settled into stereo.
                if (sc == 30 && !g_stereoGraphArmed.exchange(true)) {
                    g_graphLogPath = g_stereoGraphLogPath;
                    g_graphCaptureState.store(1, std::memory_order_release);
                    g_dumpStereoPairOnce.store(true, std::memory_order_release);
                }

                // Call 1: Left Eye
                SafeApplyEyeToViewSetup(splitParams, base, pose.headOffsetDota, pose.eyes[0].offsetDota, pose.eyes[0].anglesDeg, pose.centerFovDeg);
                if (sc <= 3 || (sc % 120) == 0) {
                    SafeDumpSplitParams(n, splitParams, ":Stage3Left");
                }
                g_origEngineAddViews(worldSession, splitParams);

                // Call 2: Right Eye (exact same simulation tick, worldSession, and frameTime!)
                SafeApplyEyeToViewSetup(splitParams, base, pose.headOffsetDota, pose.eyes[1].offsetDota, pose.eyes[1].anglesDeg, pose.centerFovDeg);
                if (sc <= 3 || (sc % 120) == 0) {
                    SafeDumpSplitParams(n, splitParams, ":Stage3Right");
                }
                g_origEngineAddViews(worldSession, splitParams);

                // Restore center pose for any post-view HUD projection.
                float zeroOff[3] = {0.0f, 0.0f, 0.0f};
                float centerAng[3] = {pose.centerPitchDeg, pose.centerYawDeg, pose.centerRollDeg};
                SafeApplyEyeToViewSetup(splitParams, base, pose.headOffsetDota, zeroOff, centerAng, pose.centerFovDeg);
                return;
            } else if (base.valid) {
                // Stage 2: Mono center pose override.
                float zeroOff[3] = {0.0f, 0.0f, 0.0f};
                float centerAng[3] = {pose.centerPitchDeg, pose.centerYawDeg, pose.centerRollDeg};
                if (SafeApplyEyeToViewSetup(splitParams, base, pose.headOffsetDota, zeroOff, centerAng, pose.centerFovDeg)) {
                    g_activeNativeMode.store(qr::kModeMonoOverride, std::memory_order_relaxed);
                    g_pendingFrameId.store(pose.frameId, std::memory_order_relaxed);
                    g_pendingQpcPublished.store(pose.qpcPublished, std::memory_order_release);
                    uint64_t ov = g_overrideApplyCount.fetch_add(1, std::memory_order_relaxed) + 1;
                    if (ov <= 5 || (ov % 120) == 0) {
                        SafeDumpSplitParams(n, splitParams, ":Stage2Override");
                    }
                    g_origEngineAddViews(worldSession, splitParams);
                    return;
                }
            }
        } else {
            g_activeNativeMode.store(qr::kModeObserve, std::memory_order_relaxed);
        }
    }

    // Arm 1-frame live DX11 render-graph capture once in-match (first-person pitch < 45 OR after 40 frames).
    if (splitParams && g_dx11GraphHooksInstalled.load(std::memory_order_relaxed) &&
        g_graphCaptureState.load(std::memory_order_relaxed) == 0 && n >= 20) {
        const auto* words = reinterpret_cast<const uint64_t*>(splitParams);
        const auto* viewSetup = reinterpret_cast<const uint8_t*>(words[4]);
        float pitch = 60.0f;
        if (viewSetup) std::memcpy(&pitch, viewSetup + 0x4b8, 4);
        if (pitch < 45.0f || n >= 40) {
            int expected = 0;
            g_graphCaptureState.compare_exchange_strong(expected, 1);
        }
    }

    if (splitParams) {
        bool shouldLog = (n <= 5 || (n % 120) == 0);
        if (!shouldLog) {
            const auto* words = reinterpret_cast<const uint64_t*>(splitParams);
            const auto* viewSetup = reinterpret_cast<const uint8_t*>(words[4]);
            if (viewSetup) {
                float pitch = 0.0f, yaw = 0.0f;
                std::memcpy(&pitch, viewSetup + 0x4b8, 4);
                std::memcpy(&yaw, viewSetup + 0x4bc, 4);
                uint64_t nowTick = GetTickCount64();
                if ((std::fabs(pitch - g_lastLoggedPitch) > 2.0f || std::fabs(yaw - g_lastLoggedYaw) > 2.0f) &&
                    nowTick - g_lastCamLogTick.load(std::memory_order_relaxed) >= 250) {
                    g_lastLoggedPitch = pitch;
                    g_lastLoggedYaw = yaw;
                    g_lastCamLogTick.store(nowTick, std::memory_order_relaxed);
                    shouldLog = true;
                }
            }
        }
        if (shouldLog) {
            SafeDumpSplitParams(n, splitParams, "");
        }
    }

    g_origEngineAddViews(worldSession, splitParams);
}

void __fastcall HookRenderCameraBuilder(
    void* outCamera,
    const float* origin3,
    const float* angles3,
    float zNear,
    float zFar,
    float fov,
    float aspect,
    float subrectLeft,
    float subrectBottom,
    float subrectRight,
    float subrectTop) {
    uint64_t n = g_cameraBuildCount.fetch_add(1, std::memory_order_relaxed) + 1;
    uint32_t mode = g_activeNativeMode.load(std::memory_order_relaxed);
    if (n <= 6 || (n % 120) == 0 ||
        (mode == qr::kModeMonoOverride && g_overrideApplyCount.load(std::memory_order_relaxed) <= 5) ||
        (mode == qr::kModeStereo && g_stereoSubmitCount.load(std::memory_order_relaxed) <= 3)) {
        if (origin3 && angles3) {
            qr::Logf("[CameraBuilder] #%llu out=%p pos=(%.2f,%.2f,%.2f) ang=(%.2f,%.2f,%.2f) fov=%.2f asp=%.4f near=%.2f far=%.1f subrect=(%.3f,%.3f,%.3f,%.3f)",
                static_cast<unsigned long long>(n), outCamera,
                origin3[0], origin3[1], origin3[2],
                angles3[0], angles3[1], angles3[2],
                fov, aspect, zNear, zFar,
                subrectLeft, subrectBottom, subrectRight, subrectTop);
        }
    }
    g_origRenderCameraBuilder(outCamera, origin3, angles3, zNear, zFar, fov, aspect,
        subrectLeft, subrectBottom, subrectRight, subrectTop);
}

void* FindSwapChainPresentAddress() {
    WNDCLASSEXW wc{};
    wc.cbSize = sizeof(wc);
    wc.lpfnWndProc = DefWindowProcW;
    wc.hInstance = GetModuleHandleW(nullptr);
    wc.lpszClassName = L"QR_DummyDx11Window";
    RegisterClassExW(&wc);

    HWND hwnd = CreateWindowExW(0, wc.lpszClassName, L"", WS_OVERLAPPEDWINDOW,
        0, 0, 100, 100, nullptr, nullptr, wc.hInstance, nullptr);
    if (!hwnd) {
        UnregisterClassW(wc.lpszClassName, wc.hInstance);
        return nullptr;
    }

    DXGI_SWAP_CHAIN_DESC sd{};
    sd.BufferCount = 1;
    sd.BufferDesc.Width = 64;
    sd.BufferDesc.Height = 64;
    sd.BufferDesc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    sd.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
    sd.OutputWindow = hwnd;
    sd.SampleDesc.Count = 1;
    sd.Windowed = TRUE;
    sd.SwapEffect = DXGI_SWAP_EFFECT_DISCARD;

    IDXGISwapChain* sc = nullptr;
    ID3D11Device* dev = nullptr;
    ID3D11DeviceContext* ctx = nullptr;
    D3D_FEATURE_LEVEL fl = D3D_FEATURE_LEVEL_11_0;
    HRESULT hr = D3D11CreateDeviceAndSwapChain(
        nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, 0, nullptr, 0,
        D3D11_SDK_VERSION, &sd, &sc, &dev, &fl, &ctx);
    if (FAILED(hr)) {
        hr = D3D11CreateDeviceAndSwapChain(
            nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0, nullptr, 0,
            D3D11_SDK_VERSION, &sd, &sc, &dev, &fl, &ctx);
    }

    void* presentAddr = nullptr;
    if (SUCCEEDED(hr) && sc) {
        void** vtable = *reinterpret_cast<void***>(sc);
        presentAddr = vtable[8]; // IDXGISwapChain::Present
    }

    if (ctx) ctx->Release();
    if (dev) dev->Release();
    if (sc) sc->Release();
    DestroyWindow(hwnd);
    UnregisterClassW(wc.lpszClassName, wc.hInstance);
    return presentAddr;
}

HMODULE WaitForModule(const wchar_t* name, int maxWaitMs) {
    const int stepMs = 100;
    for (int waited = 0; waited < maxWaitMs; waited += stepMs) {
        if (HMODULE h = GetModuleHandleW(name)) return h;
        Sleep(stepMs);
    }
    return nullptr;
}

bool g_hooksActive = false;

} // namespace

namespace qr {

bool InstallObservationHooks() {
    QueryPerformanceFrequency(&g_qpcFreq);
    g_frameMs.reserve(128);
    g_poseToPresentMs.reserve(128);

    wchar_t exeBuf[MAX_PATH * 4] = {};
    DWORD len = GetModuleFileNameW(nullptr, exeBuf, static_cast<DWORD>(std::size(exeBuf)));
    auto binDir = std::filesystem::path(std::wstring(exeBuf, len)).parent_path();
    g_graphLogPath = (binDir / L"qr_rendergraph.log").wstring();
    g_stereoGraphLogPath = (binDir / L"qr_rendergraph_stereo.log").wstring();
    g_stereoLeftBmpPath = (binDir / L"qr_stage3_left.bmp").wstring();
    g_stereoRightBmpPath = (binDir / L"qr_stage3_right.bmp").wstring();

    Logf("[Init] Waiting for engine2.dll, client.dll, rendersystemdx11.dll...");
    HMODULE hEngine2 = WaitForModule(L"engine2.dll", 30000);
    HMODULE hRenderDx11 = WaitForModule(L"rendersystemdx11.dll", 30000);
    HMODULE hClient = WaitForModule(L"client.dll", 60000);

    if (!hEngine2 || !hRenderDx11 || !hClient) {
        Logf("[Init] ABORT (Rule 7): missing module(s) engine2=%p rendersystemdx11=%p client=%p -> staying passive",
            hEngine2, hRenderDx11, hClient);
        return false;
    }

    PeView enginePe{}, clientPe{};
    if (!enginePe.InitFromMemory(reinterpret_cast<const uint8_t*>(hEngine2)) ||
        !clientPe.InitFromMemory(reinterpret_cast<const uint8_t*>(hClient))) {
        Logf("[Init] ABORT (Rule 7): PE header parse failed -> staying passive");
        return false;
    }

    EngineTargets et = ResolveEngine2Targets(enginePe);
    ClientTargets ct = ResolveClientTargets(clientPe);
    void* presentAddr = FindSwapChainPresentAddress();

    if (!et.ok() || !ct.ok() || !presentAddr) {
        Logf("[Init] ABORT (Rule 7): signature resolution incomplete. engineErr='%s' clientErr='%s' present=%p -> zero hooks installed",
            et.error.c_str(), ct.error.c_str(), presentAddr);
        return false;
    }

    auto* pEngineAddViews = reinterpret_cast<uint8_t*>(hEngine2) + et.addViewsSplitScreen.beginRva;
    auto* pCamBuilder = reinterpret_cast<uint8_t*>(hEngine2) + et.renderCameraBuilder.beginRva;
    auto* pClientAddViews = reinterpret_cast<uint8_t*>(hClient) + ct.addViewsToSceneSystem.beginRva;

    Logf("[Init] All signatures resolved cleanly:");
    Logf("  IDXGISwapChain::Present                         = %p", presentAddr);
    Logf("  client!loopmodegame::AddViewsToSceneSystem      = %p (RVA 0x%x)", pClientAddViews, ct.addViewsToSceneSystem.beginRva);
    Logf("  engine2!AddViewsToSceneSystemForSplitScreenSlot = %p (RVA 0x%x)", pEngineAddViews, et.addViewsSplitScreen.beginRva);
    Logf("  engine2!CRenderCameraBuilder                    = %p (RVA 0x%x)", pCamBuilder, et.renderCameraBuilder.beginRva);

    if (MH_Initialize() != MH_OK) {
        Logf("[Init] ABORT: MH_Initialize failed");
        return false;
    }

    bool created =
        MH_CreateHook(presentAddr, reinterpret_cast<void*>(&HookPresent), reinterpret_cast<void**>(&g_origPresent)) == MH_OK &&
        MH_CreateHook(pClientAddViews, reinterpret_cast<void*>(&HookClientAddViews), reinterpret_cast<void**>(&g_origClientAddViews)) == MH_OK &&
        MH_CreateHook(pEngineAddViews, reinterpret_cast<void*>(&HookEngineAddViewsSplit), reinterpret_cast<void**>(&g_origEngineAddViews)) == MH_OK &&
        MH_CreateHook(pCamBuilder, reinterpret_cast<void*>(&HookRenderCameraBuilder), reinterpret_cast<void**>(&g_origRenderCameraBuilder)) == MH_OK;

    if (!created || MH_EnableHook(MH_ALL_HOOKS) != MH_OK) {
        Logf("[Init] ABORT (Rule 7): MinHook create/enable failed -> rolling back all hooks");
        MH_Uninitialize();
        return false;
    }

    g_hooksActive = true;
    Logf("[Init] Stage 1/2/3 hooks ACTIVE (DX11 render graph + Stage 2 mono + Stage 3 same-tick dual-eye stereo ready).");
    return true;
}

void RemoveObservationHooks() {
    if (!g_hooksActive) return;
    MH_DisableHook(MH_ALL_HOOKS);
    MH_Uninitialize();
    for (int i = 0; i < 2; ++i) {
        if (g_eyeColorTex[i]) { g_eyeColorTex[i]->Release(); g_eyeColorTex[i] = nullptr; }
        if (g_eyeDepthTex[i]) { g_eyeDepthTex[i]->Release(); g_eyeDepthTex[i] = nullptr; }
    }
    if (g_lastWorldColorTex) { g_lastWorldColorTex->Release(); g_lastWorldColorTex = nullptr; }
    if (g_lastMainDepthTex) { g_lastMainDepthTex->Release(); g_lastMainDepthTex = nullptr; }
    if (g_d3dDevice) { g_d3dDevice->Release(); g_d3dDevice = nullptr; }
    g_poseConsumer.Close();
    g_hooksActive = false;
    Logf("[Shutdown] Hooks cleanly removed.");
}

} // namespace qr
