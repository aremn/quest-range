#include "eye_exporter.hpp"
#include "log.hpp"

#include <windows.h>
#include <dxgi1_2.h>
#include <atomic>

namespace qr {
namespace {

bool IsRgba8(DXGI_FORMAT format) {
    return format == DXGI_FORMAT_R8G8B8A8_UNORM || format == DXGI_FORMAT_R8G8B8A8_TYPELESS
        || format == DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
}

// Moves a handle into the target process and returns its value there, or 0.
uint64_t GiveTo(HANDLE process, HANDLE local) {
    HANDLE remote = nullptr;
    BOOL ok = DuplicateHandle(GetCurrentProcess(), local, process, &remote, 0, FALSE,
        DUPLICATE_SAME_ACCESS | DUPLICATE_CLOSE_SOURCE);
    return ok ? reinterpret_cast<uint64_t>(remote) : 0;
}

} // namespace

void EyeExporter::Release() {
    for (auto*& texture : textures_) {
        if (texture) texture->Release();
        texture = nullptr;
    }
    if (fence_) fence_->Release();
    fence_ = nullptr;
    width_ = height_ = sharedPid_ = 0;
    slot_ = newest_ = -1;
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

bool EyeExporter::CopyEye(ID3D11DeviceContext* ctx, ID3D11Texture2D* src, int eye, PoseRingBuffer* ring) {
    if (failed_ || !ctx || !src || !ring) return false;
    if (eye == 0) {
        if (!Prepare(src, ring)) {
            failed_ = true; // Logged once. Quest.exe reports that no pairs arrive.
            return false;
        }
        slot_ = PickSlot(ring);
    }
    if (slot_ < 0) return false;
    ctx->CopySubresourceRegion(textures_[slot_], static_cast<UINT>(eye), 0, 0, 0, src, 0, nullptr);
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
