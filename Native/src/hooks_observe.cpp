#include "hooks_observe.hpp"
#include "log.hpp"
#include "pe_resolver.hpp"

#include <MinHook.h>
#include <d3d11.h>
#include <dxgi.h>

#include <algorithm>
#include <array>
#include <atomic>
#include <cmath>
#include <cstdint>
#include <mutex>
#include <vector>

namespace {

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

PresentFn g_origPresent = nullptr;
ClientAddViewsFn g_origClientAddViews = nullptr;
EngineAddViewsSplitFn g_origEngineAddViews = nullptr;
RenderCameraBuilderFn g_origRenderCameraBuilder = nullptr;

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

    {
        std::lock_guard lock(g_presentStatsMutex);
        if (n == 1 || (n % 120) == 0) {
            LogSwapChainInfo(swapChain);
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
            qr::Logf("[ClientAddViews] #%llu tid=%lu rect=[%u,%u,%u,%u]",
                static_cast<unsigned long long>(n),
                static_cast<unsigned long>(GetCurrentThreadId()),
                viewportRect[0], viewportRect[1], viewportRect[2], viewportRect[3]);
        } else {
            qr::Logf("[ClientAddViews] #%llu tid=%lu rect=null",
                static_cast<unsigned long long>(n),
                static_cast<unsigned long>(GetCurrentThreadId()));
        }
    }
    return g_origClientAddViews(self, outResult, p3, p4, p5, viewportRect, p7);
}

void SafeDumpSplitParams(uint64_t callNum, const void* splitParams) {
    __try {
        const auto* words = reinterpret_cast<const uint64_t*>(splitParams);
        int32_t slot = static_cast<int32_t>(words[1]);
        const auto* vp = reinterpret_cast<const uint32_t*>(words[2]);
        double frameTime = 0.0;
        std::memcpy(&frameTime, &words[3], sizeof(double));
        const auto* viewSetup = reinterpret_cast<const uint8_t*>(words[4]);

        uint32_t vpW = vp ? vp[3] : 0;
        uint32_t vpH = vp ? vp[4] : 0;

        if (viewSetup) {
            auto f32 = [&](size_t off) {
                float v = 0.0f;
                std::memcpy(&v, viewSetup + off, 4);
                return v;
            };
            uint8_t flags = viewSetup[0x551];
            qr::Logf("[EngineAddViews] #%llu tid=%lu slot=%d vp=(%u x %u) t=%.3f | CViewSetup: fov=%.2f pos=(%.2f,%.2f,%.2f) ang=(%.2f,%.2f,%.2f) near=%.2f far=%.1f aspect=%.4f flags=0x%02x",
                static_cast<unsigned long long>(callNum),
                static_cast<unsigned long>(GetCurrentThreadId()),
                slot, vpW, vpH, frameTime,
                f32(0x498),
                f32(0x4a0), f32(0x4a4), f32(0x4a8),
                f32(0x4b8), f32(0x4bc), f32(0x4c0),
                f32(0x4c4), f32(0x4c8), f32(0x4d4),
                static_cast<unsigned>(flags));

            // On first 2 samples, dump candidate float offsets in [0x420..0x570] to verify layout empirically.
            if (callNum <= 2) {
                for (size_t off = 0x420; off < 0x570; off += 16) {
                    qr::Logf("  CViewSetup+0x%03zx: %10.4f %10.4f %10.4f %10.4f",
                        off, f32(off), f32(off + 4), f32(off + 8), f32(off + 12));
                }
            }
        }
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        qr::Logf("[EngineAddViews] #%llu SEH while inspecting splitParams", static_cast<unsigned long long>(callNum));
    }
}

void __fastcall HookEngineAddViewsSplit(void* worldSession, void* splitParams) {
    uint64_t n = g_engineAddViewsCount.fetch_add(1, std::memory_order_relaxed) + 1;
    if (splitParams && (n <= 5 || (n % 240) == 0)) {
        SafeDumpSplitParams(n, splitParams);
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
    if (n <= 6 || (n % 240) == 0) {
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

    // All-or-nothing MinHook creation & atomic enable.
    if (MH_Initialize() != MH_OK) {
        Logf("[Init] ABORT: MH_Initialize failed");
        return false;
    }

    bool created =
        MH_CreateHook(presentAddr, reinterpret_cast<void*>(&HookPresent), reinterpret_cast<void**>(&g_origPresent)) == MH_OK &&
        MH_CreateHook(pClientAddViews, reinterpret_cast<void*>(&HookClientAddViews), reinterpret_cast<void**>(&g_origClientAddViews)) == MH_OK &&
        MH_CreateHook(pEngineAddViews, reinterpret_cast<void*>(&HookEngineAddViewsSplit), reinterpret_cast<void**>(&g_origEngineAddViews)) == MH_OK &&
        MH_CreateHook(pCamBuilder, reinterpret_cast<void*>(&HookRenderCameraBuilder), reinterpret_cast<void**>(&g_origRenderCameraBuilder)) == MH_OK;

    if (!created) {
        Logf("[Init] ABORT (Rule 7): MH_CreateHook failed -> rolling back all hooks");
        MH_Uninitialize();
        return false;
    }

    if (MH_EnableHook(MH_ALL_HOOKS) != MH_OK) {
        Logf("[Init] ABORT (Rule 7): MH_EnableHook failed -> rolling back all hooks");
        MH_Uninitialize();
        return false;
    }

    g_hooksActive = true;
    Logf("[Init] Stage 1 observation hooks ACTIVE (read-only, zero render changes).");
    return true;
}

void RemoveObservationHooks() {
    if (!g_hooksActive) return;
    MH_DisableHook(MH_ALL_HOOKS);
    MH_Uninitialize();
    g_hooksActive = false;
    Logf("[Shutdown] Stage 1 hooks cleanly removed.");
}

} // namespace qr
