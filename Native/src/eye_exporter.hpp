#pragma once
#include "pose_ring.hpp"

#include <d3d11_4.h>
#include <cstdint>

namespace qr {

// Hands finished eye pairs to Quest.exe through shared D3D11 textures. Render thread only.
// A shared fence tells Quest.exe when the GPU has finished a pair, so neither process waits for the other.
class EyeExporter {
public:
    // Copies one eye (0 left, 1 right) into the pair being assembled.
    bool CopyEye(ID3D11DeviceContext* ctx, ID3D11Texture2D* src, int eye, PoseRingBuffer* ring);
    // Publishes the pair after both eyes were copied.
    void Publish(ID3D11DeviceContext* ctx, uint64_t frameId, PoseRingBuffer* ring);
    void Release();
    uint64_t Published() const { return value_; }

private:
    bool Prepare(ID3D11Texture2D* src, PoseRingBuffer* ring);
    bool ShareWith(PoseRingBuffer* ring);
    int PickSlot(PoseRingBuffer* ring);

    ID3D11Texture2D* textures_[kEyePairSlots] = {};
    ID3D11Fence* fence_ = nullptr;
    uint64_t value_ = 0;
    uint32_t width_ = 0, height_ = 0, sharedPid_ = 0;
    int slot_ = -1, newest_ = -1;
    bool failed_ = false;
};

} // namespace qr
