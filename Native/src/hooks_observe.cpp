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

// Stage 2: Shared-memory OpenXR pose consumer & pose->Present latency tracker.
qr::PoseRingConsumer g_poseConsumer;
std::atomic<uint64_t> g_pendingFrameId{0};
std::atomic<int64_t> g_pendingQpcPublished{0};
std::atomic<bool> g_monoOverrideActive{false};
std::vector<double> g_poseToPresentMs;
std::atomic<uint64_t> g_overrideApplyCount{0};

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
    g_origOMSetRT(ctx, numViews, rtvs, dsv);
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
                g_monoOverrideActive.load(std::memory_order_relaxed) ? qr::kModeMonoOverride : qr::kModeObserve);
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

bool SafeApplyMonoPose(void* splitParams, const qr::PoseRingSlot& pose) {
    __try {
        const auto* words = reinterpret_cast<const uint64_t*>(splitParams);
        auto* viewSetup = reinterpret_cast<uint8_t*>(words[4]);
        if (!viewSetup) return false;

        // Apply 6DoF head translation relative to hero eye anchor (origin at +0x4a0 and secondary cull origin at +0x554).
        float orig[3] = {};
        std::memcpy(orig, viewSetup + 0x4a0, 12);
        orig[0] += pose.headOffsetDota[0];
        orig[1] += pose.headOffsetDota[1];
        orig[2] += pose.headOffsetDota[2];
        std::memcpy(viewSetup + 0x4a0, orig, 12);
        std::memcpy(viewSetup + 0x554, orig, 12);

        // Apply direct OpenXR QAngle (pitch, yaw, roll) to both main camera (+0x4b8) and cull camera (+0x560).
        float ang[3] = {pose.centerPitchDeg, pose.centerYawDeg, pose.centerRollDeg};
        std::memcpy(viewSetup + 0x4b8, ang, 12);
        std::memcpy(viewSetup + 0x560, ang, 12);

        if (pose.centerFovDeg > 20.0f && pose.centerFovDeg < 150.0f) {
            std::memcpy(viewSetup + 0x498, &pose.centerFovDeg, 4);
        }
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        return false;
    }
}

std::atomic<uint64_t> g_lastCamLogTick{0};
float g_lastLoggedPitch = -9999.0f;
float g_lastLoggedYaw = -9999.0f;

void __fastcall HookEngineAddViewsSplit(void* worldSession, void* splitParams) {
    uint64_t n = g_engineAddViewsCount.fetch_add(1, std::memory_order_relaxed) + 1;

    // Stage 2: Check shared memory for an active OpenXR pose (only overrides if Quest.exe / Stage 2 producer is live).
    bool appliedOverride = false;
    if (splitParams) {
        LARGE_INTEGER now{};
        QueryPerformanceCounter(&now);
        qr::PoseRingSlot pose{};
        if (g_poseConsumer.TryReadLatest(pose, now.QuadPart, g_qpcFreq.QuadPart)) {
            if (SafeApplyMonoPose(splitParams, pose)) {
                appliedOverride = true;
                g_monoOverrideActive.store(true, std::memory_order_relaxed);
                g_pendingFrameId.store(pose.frameId, std::memory_order_relaxed);
                g_pendingQpcPublished.store(pose.qpcPublished, std::memory_order_release);
                uint64_t ov = g_overrideApplyCount.fetch_add(1, std::memory_order_relaxed) + 1;
                if (ov <= 5 || (ov % 120) == 0) {
                    SafeDumpSplitParams(n, splitParams, ":Stage2Override");
                }
            }
        } else {
            g_monoOverrideActive.store(false, std::memory_order_relaxed);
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

    if (!appliedOverride && splitParams) {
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
    if (n <= 6 || (n % 120) == 0 || (g_monoOverrideActive.load(std::memory_order_relaxed) && g_overrideApplyCount.load(std::memory_order_relaxed) <= 5)) {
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
    g_graphLogPath = (std::filesystem::path(std::wstring(exeBuf, len)).parent_path() / L"qr_rendergraph.log").wstring();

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
    Logf("[Init] Stage 1/2 hooks ACTIVE (1-frame DX11 render graph + Stage 2 shared-memory mono pose ready).");
    return true;
}

void RemoveObservationHooks() {
    if (!g_hooksActive) return;
    MH_DisableHook(MH_ALL_HOOKS);
    MH_Uninitialize();
    g_poseConsumer.Close();
    g_hooksActive = false;
    Logf("[Shutdown] Hooks cleanly removed.");
}

} // namespace qr
