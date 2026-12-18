#pragma once
#include "pose_ring.hpp"
#include <cstdint>

namespace qr {

// Reads head poses that Quest.exe publishes in shared memory.
class PoseRingConsumer {
public:
    PoseRingConsumer() = default;
    ~PoseRingConsumer();

    PoseRingConsumer(const PoseRingConsumer&) = delete;
    PoseRingConsumer& operator=(const PoseRingConsumer&) = delete;

    // The newest pose. False without Quest.exe, outside first person, or after 500 ms without a heartbeat.
    bool TryReadLatest(PoseRingSlot& outSlot, int64_t nowQpc, int64_t qpcFreq);

    // The newest pose, waiting up to timeoutMs for one after lastFrameId. This paces the game to the headset:
    // one stereo pair per headset frame, with the pose taken right before the views are built.
    bool WaitForPose(PoseRingSlot& outSlot, uint64_t lastFrameId, uint32_t timeoutMs, int64_t qpcFreq);

    void WriteTelemetry(uint64_t consumedFrameId, int64_t lastUs, int64_t p50Us, int64_t p95Us,
        uint32_t presentCount, NativeActiveMode mode);

    PoseRingBuffer* Ring() const { return view_; }

    void Close();

private:
    bool EnsureMapped(int64_t nowQpc, int64_t qpcFreq);

    void* mapping_ = nullptr;
    void* event_ = nullptr;
    PoseRingBuffer* view_ = nullptr;
    int64_t lastRetryQpc_ = 0;
};

} // namespace qr
